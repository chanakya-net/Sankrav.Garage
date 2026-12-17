package com.sankrav.garage.core.text

import androidx.annotation.StringRes

/**
 * Text a screen renders. [Resource] is a compiled string with preformatted arguments (for stringResource);
 * [Literal] is workshop or server data (names, descriptions, bill numbers) shown exactly as recorded.
 */
internal sealed interface TextValue {
    data class Resource(
        @param:StringRes val id: Int,
        val args: List<String> = emptyList(),
    ) : TextValue

    data class Literal(
        val text: String,
    ) : TextValue
}
