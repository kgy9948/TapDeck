using System.Buffers;
using System.IO.Pipelines;
using System.Net.Security;
using System.Numerics;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Connections.Features;
using Microsoft.AspNetCore.Http;

namespace PcLink;

/// <summary>
/// 폰 ↔ PC 암호화 (1.10). 같은 포트에서 첫 바이트를 보고 TLS 면 풀어 주고, 아니면 예전처럼 HTTP 로 받는다 → 예전 폰 · 시계 앱도 그대로 연결된다.
/// 인증서는 이 PC 가 만든 것이라 인증 기관 대신 지문(SHA-256)으로 확인한다. 폰은 페어링할 때 지문을 기억하고, 그 지문이 아니면 토큰을 보내지 않는다.
///  · 새로 페어링: PIN 을 보내지 않고 둘 다 PIN 을 안다는 것만 증명한다 (SPEKE, 3072비트 그룹 · 증명에 인증서 지문을 넣어 가운데에서 가로챌 수 없음)
///  · 이미 페어링한 기기: 가지고 있는 토큰으로 서로 증명하고 새 토큰을 받는다 (예전에 엿본 토큰은 못 쓰게)
/// </summary>
public static class Secure
{
    public const string Proto = "TapDeck pair 1";
    static X509Certificate2 _cert;
    /// <summary>인증서 지문 (SHA-256, 소문자 16진수). 만들지 못했으면 빈 글자 = 암호화 없이 예전처럼</summary>
    public static string Fp { get; private set; } = "";
    public static bool On => _cert != null;

    public static void Init()
    {
        try
        {
            string path = Path.Combine(HostConfig.Dir, "secure.pfx");
            X509Certificate2 c = null;
            if (File.Exists(path)) try { c = Open(File.ReadAllBytes(path)); if (!c.HasPrivateKey) c = null; } catch (CryptographicException ex) { Log.Write("보안 인증서를 읽지 못해 새로 만듦 (암호화로 연결하던 기기는 다시 페어링): " + ex.Message); }
            if (c == null)
            {
                if (BootAgent.IsAgent) return;
                using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                var r = new CertificateRequest("CN=TapDeck", k, HashAlgorithmName.SHA256);
                using var made = r.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(50));
                byte[] pfx = made.Export(X509ContentType.Pfx);
                string tmp = path + ".new"; File.WriteAllBytes(tmp, pfx); File.Move(tmp, path, true);
                c = Open(pfx);
            }
            Fp = Convert.ToHexString(SHA256.HashData(c.RawData)).ToLowerInvariant(); _cert = c;
        }
        catch (Exception ex) { Log.Write("보안 연결을 준비하지 못함 (예전 방식으로만 연결): " + ex.Message); }
    }
    static X509Certificate2 Open(byte[] pfx) => X509CertificateLoader.LoadPkcs12(pfx, null);

    // ───────────────────────── 한 포트에서 TLS 와 HTTP ─────────────────────────

    const string Mark = "tapdeck.tls";
    public static bool IsTls(HttpContext c) => c.Features.Get<IConnectionItemsFeature>()?.Items.ContainsKey(Mark) == true;

    public static async Task Serve(ConnectionContext ctx, ConnectionDelegate next)
    {
        var plain = ctx.Transport;
        byte first;
        using (var wait = CancellationTokenSource.CreateLinkedTokenSource(ctx.ConnectionClosed))
        {
            wait.CancelAfter(TimeSpan.FromSeconds(30));   // 이어만 놓고 아무 말이 없으면 끊는다
            try
            {
                var r = await plain.Input.ReadAsync(wait.Token);
                if (r.Buffer.IsEmpty) return;
                first = r.Buffer.FirstSpan[0]; plain.Input.AdvanceTo(r.Buffer.Start);
            }
            catch (OperationCanceledException) { return; }
            catch (IOException) { return; }
        }
        if (first != 0x16 || _cert == null) { await next(ctx); return; }   // 0x16 = TLS 인사
        await using var ssl = new SslStream(new Joined(plain), false);
        try
        {
            using var t = CancellationTokenSource.CreateLinkedTokenSource(ctx.ConnectionClosed); t.CancelAfter(TimeSpan.FromSeconds(15));
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = _cert, EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13 }, t.Token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception) { return; }   // 지문이 달라 폰이 끊은 것도 여기
        ctx.Items[Mark] = true;
        var input = PipeReader.Create(ssl, new StreamPipeReaderOptions(leaveOpen: true)); var output = PipeWriter.Create(ssl, new StreamPipeWriterOptions(leaveOpen: true));
        ctx.Transport = new Pair(input, output);
        try { await next(ctx); }
        finally
        {
            try { await input.CompleteAsync(); await output.CompleteAsync(); } catch { }
            try { await ssl.ShutdownAsync(); } catch { }
            ctx.Transport = plain;
        }
    }
    sealed class Pair(PipeReader i, PipeWriter o) : IDuplexPipe { public PipeReader Input => i; public PipeWriter Output => o; }

    /// <summary>읽는 관 · 쓰는 관을 흐름 하나로 (SslStream 이 쓰는 모양)</summary>
    sealed class Joined(IDuplexPipe p) : Stream
    {
        readonly Stream _in = p.Input.AsStream(true), _out = p.Output.AsStream(true);
        public override bool CanRead => true; public override bool CanWrite => true; public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override long Seek(long a, SeekOrigin b) => throw new NotSupportedException(); public override void SetLength(long v) => throw new NotSupportedException();
        public override int Read(byte[] b, int o, int n) => _in.Read(b, o, n); public override void Write(byte[] b, int o, int n) => _out.Write(b, o, n);
        public override ValueTask<int> ReadAsync(Memory<byte> b, CancellationToken c = default) => _in.ReadAsync(b, c);
        public override Task<int> ReadAsync(byte[] b, int o, int n, CancellationToken c) => _in.ReadAsync(b, o, n, c);
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> b, CancellationToken c = default) => _out.WriteAsync(b, c);
        public override Task WriteAsync(byte[] b, int o, int n, CancellationToken c) => _out.WriteAsync(b, o, n, c);
        public override void Flush() => _out.Flush(); public override Task FlushAsync(CancellationToken c) => _out.FlushAsync(c);
    }

    // ───────────────────────── PIN 증명 (SPEKE) ─────────────────────────
    // 폰 앱의 Secure.kt 와 같은 계산. 한 번에 PIN 하나만 맞혀 볼 수 있고, 주고받은 것을 모두 엿보아도 PIN 을 알아낼 수 없다

    /// <summary>RFC 3526 의 3072비트 소수 (안전 소수: (p-1)/2 도 소수)</summary>
    static readonly BigInteger P = BigInteger.Parse("0" +
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3BE39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD946E208E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF",
        System.Globalization.NumberStyles.HexNumber);
    const int Size = 384;

    static BigInteger Num(byte[] b) => new(b, isUnsigned: true, isBigEndian: true);
    static byte[] Fixed(BigInteger n) { var b = n.ToByteArray(isUnsigned: true, isBigEndian: true); if (b.Length == Size) return b; var r = new byte[Size]; b.CopyTo(r, Size - b.Length); return r; }
    public static byte[] Hash(params byte[][] parts)
    {
        // 조각마다 길이를 앞에 붙여 경계를 옮길 수 없게
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var x in parts) { h.AppendData(new[] { (byte)(x.Length >> 24), (byte)(x.Length >> 16), (byte)(x.Length >> 8), (byte)x.Length }); h.AppendData(x); }
        return h.GetHashAndReset();
    }
    static byte[] U(string s) => Encoding.UTF8.GetBytes(s ?? "");
    /// <summary>PIN → 그룹의 밑 (제곱해서 큰 소수 차수의 부분군 안으로)</summary>
    static BigInteger Base(string pin, string hostId)
    {
        var b = new byte[Size + 32];
        for (int i = 0; i * 32 < b.Length; i++) Hash(U(Proto), U("base" + i), U(hostId), U(pin)).CopyTo(b, i * 32);
        var h = Num(b) % P; return h * h % P;
    }

    public sealed class Side
    {
        readonly BigInteger _x = Num(RandomNumberGenerator.GetBytes(32)) | 1;
        public readonly byte[] Mine;
        public Side(string pin, string hostId) => Mine = Fixed(BigInteger.ModPow(Base(pin, hostId), _x, P));
        /// <summary>상대가 보낸 값으로 함께 쓰는 열쇠. 잘못된 값이면 null. app · pc 값과 인증서 지문이 모두 열쇠에 들어간다</summary>
        public byte[] Key(byte[] theirs, bool iAmApp, string fp, string hostId)
        {
            var y = Num(theirs); if (theirs.Length != Size || y <= BigInteger.One || y >= P - 1) return null;
            var z = BigInteger.ModPow(y, _x, P); if (z <= BigInteger.One || z == P - 1) return null;
            return Hash(U(Proto), iAmApp ? Mine : theirs, iAmApp ? theirs : Mine, U(fp), U(hostId), Fixed(z));
        }
    }
    public static string Mac(byte[] key, params string[] parts) => Convert.ToHexString(HMACSHA256.HashData(key, Hash(parts.Select(U).ToArray()))).ToLowerInvariant();
    public static bool Same(string a, string b) => CryptographicOperations.FixedTimeEquals(U(a), U(b));

    // ───────────────────────── 페어링 두 걸음 ─────────────────────────

    sealed record Run(byte[] Key, string Pin, DateTime At);
    static readonly Dictionary<string, Run> _runs = new();
    static readonly List<(string ip, DateTime at)> _asked = new();
    static readonly SemaphoreSlim _one = new(1, 1);

    /// <summary>폰의 값(a)을 받아 이 PC 의 값을 준다. PIN 은 이때 화면에 보이던 것</summary>
    public static async Task<(string sid, string b, string error)> Start(string a, string from = "")
    {
        // 큰 수 계산이라 한 곳에서 10초에 다섯 번까지만
        lock (_asked) { var t = DateTime.UtcNow.AddSeconds(-10); _asked.RemoveAll(x => x.at < t); if (_asked.Count(x => x.ip == from) >= 5) return (null, null, "다른 기기가 페어링하는 중입니다. 잠시 뒤 다시 하세요"); _asked.Add((from, DateTime.UtcNow)); }
        var (pin, no) = Program.Auth.PinFor(); if (no != null) return (null, null, no);
        byte[] ya; try { ya = Convert.FromHexString(a ?? ""); } catch (FormatException) { return (null, null, "잘못된 요청입니다"); }
        if (!await _one.WaitAsync(3000)) return (null, null, "다른 기기가 페어링하는 중입니다. 잠시 뒤 다시 하세요");   // 큰 수 계산을 한꺼번에 시키지 못하게
        try
        {
            var me = new Side(pin, Program.Cfg.HostId); var key = await Task.Run(() => me.Key(ya, false, Fp, Program.Cfg.HostId));
            if (key == null) return (null, null, "잘못된 요청입니다");
            string sid = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
            lock (_runs)
            {
                foreach (var k in _runs.Where(x => DateTime.UtcNow - x.Value.At > TimeSpan.FromMinutes(1)).Select(x => x.Key).ToList()) _runs.Remove(k);
                while (_runs.Count >= 8) _runs.Remove(_runs.MinBy(x => x.Value.At).Key);
                _runs[sid] = new(key, pin, DateTime.UtcNow);
            }
            return (sid, Convert.ToHexString(me.Mine).ToLowerInvariant(), null);
        }
        finally { _one.Release(); }
    }

    /// <summary>폰의 증명을 확인하고 토큰을 준다 (틀린 횟수는 예전 페어링과 함께 셈). 폰은 답의 증명을 보고 이 지문을 기억한다</summary>
    public static (bool ok, string token, string proof, string error) Finish(string sid, string proof, string device)
    {
        Run r; lock (_runs) { if (!_runs.Remove(sid ?? "", out r)) return (false, null, null, "페어링 시간이 지났습니다. 다시 하세요"); }
        if (DateTime.UtcNow - r.At > TimeSpan.FromMinutes(1)) return (false, null, null, "페어링 시간이 지났습니다. 다시 하세요");
        bool good = Same(Mac(r.Key, "app", device ?? ""), proof ?? "");
        var (ok, token, error) = Program.Auth.PairProved(r.Pin, good, device);
        return (ok, token, ok ? Mac(r.Key, "pc", token) : null, error);
    }
}
