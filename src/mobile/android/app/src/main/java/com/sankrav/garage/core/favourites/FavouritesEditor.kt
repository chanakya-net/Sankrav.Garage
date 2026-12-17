package com.sankrav.garage.core.favourites

import androidx.compose.foundation.layout.FlowRow
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.key
import androidx.compose.ui.Modifier
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.stringResource
import com.sankrav.garage.R
import com.sankrav.garage.core.money.MoneyMath
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.GarageSheet
import com.sankrav.garage.core.ui.LocalBusy
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.SectionHeader
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.core.work.ItemDraft
import com.sankrav.garage.theme.NumberType
import com.sankrav.garage.theme.Tone

@Composable
internal fun FavouritesEditor(model: FavouriteModel) {
    val state = model.state
    if (!state.visible) return
    key(state.editing != null, state.removing != null) {
        GarageSheet(onDismiss = model::dismiss, modifier = Modifier.testTag("favourites-editor")) {
            SectionHeader(stringResource(R.string.work_favourites_title))
            val ready = favouriteStatus(model)
            CompositionLocalProvider(LocalBusy provides (state.busy || !ready)) {
                when {
                    state.editing != null -> {
                        ItemFields(state.editing, ItemOptions(favourite = true, setPrices = true), model::edit)
                        Action(R.string.work_save_favourite, enabled = state.editing.valid(true, true), onClick = model::save)
                    }

                    state.removing != null -> {
                        Text(stringResource(R.string.work_remove_favourite_confirm))
                        Text(state.removing.description)
                        Action(R.string.work_remove_favourite, onClick = model::remove)
                    }

                    else -> {
                        if (ready) FavouriteList(model)
                    }
                }
            }
            Action(R.string.work_cancel, Style.Link, onClick = model::dismiss)
        }
    }
}

@Composable
internal fun favouriteStatus(model: FavouriteModel): Boolean {
    val state = model.state
    if (state.busy) LinearProgressIndicator()
    state.notice?.let { NoticeBanner(stringResource(it), Tone.Success) }
    state.error?.let { NoticeBanner(stringResource(it), Tone.Danger) }
    val ready = !retryCountdown(state.retryAt)
    if (state.showRetry && !state.busy) {
        Action(R.string.app_retry, Style.Secondary, enabled = ready, onClick = model::reload)
    }
    return ready && !state.busy && !state.listUnavailable
}

@Composable
private fun FavouriteList(model: FavouriteModel) {
    Action(R.string.work_add_favourite) { model.edit(ItemDraft()) }
    if (model.items.isEmpty() && !model.state.busy && model.state.error == null) Text(stringResource(R.string.work_no_favourites))
    model.items.forEach { item ->
        HorizontalDivider()
        Text(item.description)
        Text(stringResource(kindLabel(item.kind)) + " · " + item.unit)
        item.unitPricePaise?.let { Text(MoneyMath.formatRupees(it), style = NumberType.body) }
        FlowRow {
            Action(R.string.work_edit_line, Style.Link) { model.edit(ItemDraft.favourite(item, true)) }
            Action(R.string.work_remove_favourite, Style.Link) { model.confirmRemoval(item) }
        }
    }
}
