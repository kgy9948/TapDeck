package com.pclink.companion.wear

import okhttp3.OkHttpClient
import java.math.BigInteger
import java.security.MessageDigest
import java.security.SecureRandom
import java.security.cert.CertificateException
import java.security.cert.X509Certificate
import javax.crypto.Mac
import javax.crypto.spec.SecretKeySpec
import javax.net.ssl.SSLContext
import javax.net.ssl.SSLException
import javax.net.ssl.X509TrustManager

/**
 * PC 와 암호화 (PC 1.10 부터, 같은 포트). PC 가 스스로 만든 인증서라서 인증 기관 대신 지문(SHA-256)으로 확인한다.
 * 지문은 페어링할 때 PIN 으로 서로 확인하며 받고, 그 지문이 아니면 토큰을 보내기 전에 끊는다. 계산은 PC 의 Secure.cs 와 같다
 */
object Secure {
    private const val PROTO = "TapDeck pair 1"
    private const val SIZE = 384
    /** RFC 3526 의 3072비트 소수 */
    private val P = BigInteger(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD129024E088A67CC74020BBEA63B139B22514A08798E3404DDEF9519B3CD3A431B302B0A6DF25F1437" +
        "4FE1356D6D51C245E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7EDEE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3DC2007CB8A163BF05" +
        "98DA48361C55D39A69163FA8FD24CF5F83655D23DCA3AD961C62F356208552BB9ED529077096966D670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B" +
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9DE2BCBF6955817183995497CEA956AE515D2261898FA051015728E5A8AAAC42DAD33170D04507A33" +
        "A85521ABDF1CBA64ECFB850458DBEF0A8AEA71575D060C7DB3970F85A6E1E4C7ABF5AE8CDB0933D71E8C94E04A25619DCEE3D2261AD2EE6BF12FFA06D98A0864" +
        "D87602733EC86A64521F2B18177B200CBBE117577A615D6C770988C0BAD946E208E24FA074E5AB3143DB5BFCE0FD108E4B82D120A93AD2CAFFFFFFFFFFFFFFFF", 16)
    private val rnd = SecureRandom()

    fun hex(b: ByteArray) = b.joinToString("") { "%02x".format(it) }
    fun unhex(s: String): ByteArray = ByteArray(s.length / 2) { s.substring(it * 2, it * 2 + 2).toInt(16).toByte() }
    fun sha(b: ByteArray): ByteArray = MessageDigest.getInstance("SHA-256").digest(b)
    /** 조각마다 길이를 앞에 붙여 경계를 옮길 수 없게 */
    fun hash(vararg parts: ByteArray): ByteArray {
        val h = MessageDigest.getInstance("SHA-256")
        for (x in parts) { h.update(byteArrayOf((x.size ushr 24).toByte(), (x.size ushr 16).toByte(), (x.size ushr 8).toByte(), x.size.toByte())); h.update(x) }
        return h.digest()
    }
    fun mac(key: ByteArray, vararg parts: String): String =
        hex(Mac.getInstance("HmacSHA256").apply { init(SecretKeySpec(key, "HmacSHA256")) }.doFinal(hash(*parts.map { it.toByteArray() }.toTypedArray())))
    fun same(a: String, b: String) = MessageDigest.isEqual(a.toByteArray(), b.toByteArray())
    fun nonce(): String = hex(ByteArray(24).also { rnd.nextBytes(it) })

    private fun fixed(n: BigInteger): ByteArray { val b = n.toByteArray().let { if (it.size > SIZE) it.copyOfRange(it.size - SIZE, it.size) else it }; return ByteArray(SIZE).also { b.copyInto(it, SIZE - b.size) } }
    private fun base(pin: String, hostId: String): BigInteger {
        val b = ByteArray(SIZE + 32)
        for (i in 0 until b.size / 32) hash(PROTO.toByteArray(), "base$i".toByteArray(), hostId.toByteArray(), pin.toByteArray()).copyInto(b, i * 32)
        val h = BigInteger(1, b).mod(P); return h.multiply(h).mod(P)
    }

    /** PIN 증명의 한쪽. mine 을 보내고 상대 값으로 열쇠를 만든다 (잘못된 값이면 null) */
    class Side(pin: String, private val hostId: String) {
        private val x = BigInteger(1, ByteArray(32).also { rnd.nextBytes(it) }).setBit(0)
        val mine: ByteArray = fixed(base(pin, hostId).modPow(x, P))
        fun key(theirs: ByteArray, app: Boolean, fp: String): ByteArray? {
            val y = BigInteger(1, theirs); val top = P.subtract(BigInteger.ONE)
            if (theirs.size != SIZE || y <= BigInteger.ONE || y >= top) return null
            val z = y.modPow(x, P); if (z <= BigInteger.ONE || z == top) return null
            return hash(PROTO.toByteArray(), if (app) mine else theirs, if (app) theirs else mine, fp.toByteArray(), hostId.toByteArray(), fixed(z))
        }
    }

    /** 지문으로만 확인하는 연결. ok(주소, 지문) 이 참인 PC 에만 요청을 보낸다 */
    fun pinned(b: OkHttpClient.Builder, ok: (String, String) -> Boolean): OkHttpClient.Builder {
        val tm = object : X509TrustManager {
            override fun checkClientTrusted(chain: Array<X509Certificate>, authType: String) = throw CertificateException()
            override fun checkServerTrusted(chain: Array<X509Certificate>, authType: String) { if (chain.isEmpty()) throw CertificateException() }   // 주소와 짝인지는 아래 hostnameVerifier 에서
            override fun getAcceptedIssuers(): Array<X509Certificate> = emptyArray()
        }
        val c = SSLContext.getInstance("TLS").apply { init(null, arrayOf(tm), rnd) }
        return b.sslSocketFactory(c.socketFactory, tm).hostnameVerifier { host, s -> try { ok(host, hex(sha(s.peerCertificates[0].encoded))) } catch (_: SSLException) { false } }
    }
    /** 인증서를 가리지 않고 연결해 지문만 보는 연결. 토큰처럼 비밀인 것은 보내지 않는다 (handshake.peerCertificates 는 모르는 인증 기관이면 비어 있어 쓸 수 없음) */
    class Loose(b: OkHttpClient.Builder) {
        /** 마지막으로 만난 PC 의 지문 */
        @Volatile var fp = ""; private set
        val http: OkHttpClient = pinned(b) { _, f -> fp = f; true }.build()
    }
}
