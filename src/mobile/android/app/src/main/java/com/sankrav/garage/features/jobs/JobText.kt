package com.sankrav.garage.features.jobs

import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.ReadOnlyComposable
import androidx.compose.ui.Modifier
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.res.pluralStringResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.TextStyle
import com.sankrav.garage.R
import com.sankrav.garage.core.text.TextValue
import com.sankrav.garage.core.ui.localizedCount
import com.sankrav.garage.theme.Tone
import java.util.Locale
import kotlin.math.abs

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

internal fun handoverTone(days: Long): Tone =
    when {
        days < 0 -> Tone.Danger
        days == 0L -> Tone.Warning
        else -> Tone.Success
    }

@Composable
internal fun handoverLabel(days: Long): String {
    if (days == 0L) return stringResource(R.string.ui_due_today)
    val count = abs(days)
    val resource = if (days < 0) R.plurals.ui_days_overdue else R.plurals.ui_due_in_days
    return pluralStringResource(resource, count.toInt(), localizedCount(count))
}

internal fun shortName(name: String): String {
    val words = name.trim().split(Regex("""\s+"""), limit = 3)
    val first = words.first()
    val prefix = first.removeSuffix(".")
    val title = prefix.lowercase() in setOf("dr", "mr", "mrs", "ms", "prof", "sri", "shri")
    return if (words.size > 1 && (title || prefix.length == 1)) words[1] else first
}
