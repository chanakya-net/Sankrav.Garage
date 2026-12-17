package com.sankrav.garage.core.text

import java.util.Locale

/** Registration plate helpers mirroring the server's ContactNormalization, plus display grouping. */
internal object PlateFormat {
    private val indian = Regex("^([A-Z]{2})(\\d{1,2})([A-Z]{1,3})?(\\d{1,4})$")
    private val bharat = Regex("^(\\d{2})(BH)(\\d{4})([A-Z]{1,2})$")
    private val whitespace = Regex("\\s+")

    /** Display form kept by the server: capitals, trimmed, runs of spaces collapsed to one. */
    fun format(raw: String?): String =
        raw
            .orEmpty()
            .trim()
            .replace(whitespace, " ")
            .uppercase(Locale.ROOT)

    /** Search form: capital letters and digits only, so mh 12-ab 1234 and MH12AB1234 match. */
    fun searchForm(raw: String?): String = format(raw).filter { it in 'A'..'Z' || it in '0'..'9' }

    /** Plate as people read it: KA01AB1234 becomes KA 01 AB 1234. Unrecognised shapes use [format]. */
    fun group(raw: String?): String {
        val compact = searchForm(raw)
        val groups = (bharat.matchEntire(compact) ?: indian.matchEntire(compact))?.groupValues?.drop(1)
        return groups?.filter { it.isNotEmpty() }?.joinToString(" ") ?: format(raw)
    }
}
