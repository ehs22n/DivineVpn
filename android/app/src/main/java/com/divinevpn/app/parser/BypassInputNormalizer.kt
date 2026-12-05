package com.divinevpn.app.parser

import java.net.URI

data class DomainNormalizeResult(
    val valid: Boolean,
    val pattern: String = "",
    val includeSubdomains: Boolean = true,
    val error: String? = null
)

object BypassInputNormalizer {
    private val domainRegex = Regex("^[a-zA-Z0-9]([a-zA-Z0-9\\-.]*[a-zA-Z0-9])?$")

    fun normalizeDomain(rawInput: String, includeSubdomains: Boolean): DomainNormalizeResult {
        val trimmed = rawInput.trim()
        if (trimmed.isEmpty()) {
            return DomainNormalizeResult(false, error = "Enter a domain or URL, such as example.com.")
        }

        var s = trimmed
        var forceSubdomains = includeSubdomains

        if (s.contains("://")) {
            val host = runCatching { URI(s).host }.getOrNull()
            if (host.isNullOrBlank()) {
                return DomainNormalizeResult(false, error = "Unable to extract hostname from URL.")
            }
            s = host
        } else {
            val slash = s.indexOf('/')
            if (slash >= 0) s = s.substring(0, slash)
            val colon = s.lastIndexOf(':')
            if (colon > 0 && s.substring(colon + 1).toIntOrNull() != null) {
                s = s.substring(0, colon)
            }
        }

        if (s.startsWith("*.")) {
            s = s.substring(2)
            forceSubdomains = true
        } else if (s.startsWith(".")) {
            s = s.substring(1)
            forceSubdomains = true
        }

        s = s.trim().trimEnd('.').lowercase()
        if (s.isEmpty() || s.length > 253 || !domainRegex.matches(s)) {
            return DomainNormalizeResult(false, error = "Invalid domain format. Example: bank.ir or app.site.com")
        }

        return DomainNormalizeResult(true, s, forceSubdomains, null)
    }
}
