package com.sankrav.garage

import com.sankrav.garage.core.text.TextValue
import java.io.File
import java.util.Locale
import javax.xml.parsers.DocumentBuilderFactory

/** Reads the compiled string resources straight from res/ so tests can assert the text a person would read. */
internal object TestStrings {
    val directories: List<String> =
        listOf("values") + listOf("bn", "gu", "hi", "kn", "ml", "mr", "ta", "te").map { "values-$it-rIN" }

    private val names: Map<Int, String> by lazy {
        R.string::class.java.fields.associate { it.getInt(null) to it.name }
    }
    private val cache = mutableMapOf<String, Map<String, String>>()

    fun name(id: Int): String = checkNotNull(names[id]) { "Unknown string id $id" }

    fun raw(
        id: Int,
        directory: String = "values",
    ): String = checkNotNull(table(directory)[name(id)]) { "Missing ${name(id)} in $directory" }

    fun render(
        value: TextValue,
        directory: String = "values",
    ): String =
        when (value) {
            is TextValue.Literal -> value.text
            is TextValue.Resource -> String.format(Locale.ROOT, raw(value.id, directory), *value.args.toTypedArray())
        }

    @Synchronized
    private fun table(directory: String): Map<String, String> =
        cache.getOrPut(directory) {
            val document =
                DocumentBuilderFactory
                    .newInstance()
                    .newDocumentBuilder()
                    .parse(File("src/main/res/$directory/strings.xml"))
            val nodes = document.getElementsByTagName("string")
            (0 until nodes.length).associate {
                val node = nodes.item(it)
                node.attributes.getNamedItem("name").nodeValue to node.textContent.replace("\\'", "'").replace("\\\"", "\"")
            }
        }
}
