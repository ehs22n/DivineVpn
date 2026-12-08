package com.divinevpn.app.parser

import java.nio.charset.StandardCharsets
import java.security.SecureRandom
import java.util.Base64
import javax.crypto.Cipher
import javax.crypto.spec.GCMParameterSpec
import javax.crypto.spec.SecretKeySpec

/**
 * Encrypts and decrypts DivineVpn-exclusive payloads (`divine://v1.<base64url>`)
 * using AES-256-GCM so server-issued configs only open inside DivineVpn.
 */
object DivineCodec {
    const val PREFIX = "divine://v1."
    private val AAD = "divine-vpn-v1".toByteArray(StandardCharsets.UTF_8)
    private const val KEY_MASK = 0x5A
    private val MASKED_KEY = byteArrayOf(
        0x0C.toByte(), 0xFF.toByte(), 0xA3.toByte(), 0xA3.toByte(),
        0x1D.toByte(), 0x98.toByte(), 0x0E.toByte(), 0x48.toByte(),
        0x61.toByte(), 0x06.toByte(), 0xCA.toByte(), 0x49.toByte(),
        0xF2.toByte(), 0xB4.toByte(), 0x6E.toByte(), 0x12.toByte(),
        0x75.toByte(), 0x4E.toByte(), 0xDD.toByte(), 0x19.toByte(),
        0x96.toByte(), 0x8B.toByte(), 0x7C.toByte(), 0x0C.toByte(),
        0x30.toByte(), 0x2D.toByte(), 0xCF.toByte(), 0xC9.toByte(),
        0x48.toByte(), 0xFD.toByte(), 0xDF.toByte(), 0xD2.toByte()
    )

    private fun unmaskKey(): ByteArray =
        ByteArray(MASKED_KEY.size) { i -> (MASKED_KEY[i].toInt() xor KEY_MASK).toByte() }

    fun isDivinePayload(input: String?): Boolean =
        !input.isNullOrBlank() && input.trimStart().startsWith(PREFIX, ignoreCase = true)

    fun encrypt(plaintext: String): String {
        val key = unmaskKey()
        try {
            val nonce = ByteArray(12)
            SecureRandom().nextBytes(nonce)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.ENCRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
            cipher.updateAAD(AAD)
            val ctAndTag = cipher.doFinal(plaintext.toByteArray(StandardCharsets.UTF_8))
            val combined = ByteArray(nonce.size + ctAndTag.size)
            System.arraycopy(nonce, 0, combined, 0, nonce.size)
            System.arraycopy(ctAndTag, 0, combined, nonce.size, ctAndTag.size)
            val token = Base64.getUrlEncoder().withoutPadding().encodeToString(combined)
            return PREFIX + token
        } finally {
            key.fill(0)
        }
    }

    fun tryDecrypt(input: String?): String? {
        if (!isDivinePayload(input)) return null
        val trimmed = input!!.trim()
        val body = trimmed.substring(PREFIX.length).replace(Regex("\\s+"), "")
        if (body.isEmpty()) return null

        val combined = try {
            val std = body.replace('-', '+').replace('_', '/')
            val padded = when (std.length % 4) {
                2 -> "$std=="
                3 -> "$std="
                else -> std
            }
            // Prefer java.util.Base64 in JVM unit tests as well as Android runtime
            java.util.Base64.getDecoder().decode(padded)
        } catch (_: Exception) {
            return null
        }

        if (combined.size < 28) return null

        val key = unmaskKey()
        return try {
            val nonce = combined.copyOfRange(0, 12)
            val ctAndTag = combined.copyOfRange(12, combined.size)
            val cipher = Cipher.getInstance("AES/GCM/NoPadding")
            cipher.init(Cipher.DECRYPT_MODE, SecretKeySpec(key, "AES"), GCMParameterSpec(128, nonce))
            cipher.updateAAD(AAD)
            val plain = cipher.doFinal(ctAndTag)
            String(plain, StandardCharsets.UTF_8)
        } catch (_: Exception) {
            null
        } finally {
            key.fill(0)
        }
    }
}
