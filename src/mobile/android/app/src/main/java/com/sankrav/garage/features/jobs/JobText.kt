package com.sankrav.garage.features.jobs

import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.text.TextValue
import java.util.Locale

/** The text a person reads for [TextValue]: a compiled string with its arguments, or recorded data as is. */
@Composable
@ReadOnlyComposable
internal fun TextValue.resolve(): String =
    when (this) {
        is TextValue.Resource -> stringResource(id, *args.toTypedArray())
        is TextValue.Literal -> text
    }

/** The active app language, for dates and numbers. */
@Composable
@ReadOnlyComposable
internal fun currentLocale(): Locale = LocalConfiguration.current.locales[0]

/** A job number as staff write it (SPEC screen 7): 8 reads #8. */
internal fun jobNumberText(number: String): String = if (number.startsWith(NUMBER_SIGN)) number else NUMBER_SIGN + number

/** A job number in tabular figures, shown as #8 and read out as "Job 8". */
@Composable
internal fun JobNumber(
    number: String,
    style: TextStyle,
    color: Color,
) {
    val spoken = stringResource(R.string.jobs_job_number, number.removePrefix(NUMBER_SIGN))
    Text(jobNumberText(number), modifier = Modifier.semantics { contentDescription = spoken }, style = style, color = color, maxLines = 1)
}

private const val NUMBER_SIGN = "#"

/** Text read out with its label, for values shown without a visible one. */
internal fun labelled(
    label: String,
    value: String,
): String = label + LABEL_SEPARATOR + value

private const val LABEL_SEPARATOR = ": "
