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
                if (!favouriteChange(model) && ready) FavouriteList(model)
            }
            DismissAction(model)
        }
    }
}

/**
 * Screen 16: the list sits on the page and stays there; Add, Edit and Remove open a sheet over it. Dismissing the
 * sheet returns to the list, so the section is never left blank.
 */
@Composable
internal fun FavouritesPane(model: FavouriteModel) {
    val state = model.state
    val changing = state.editing != null || state.removing != null
    // While a sheet is open it shows the status; the page keeps only the list behind it.
    val ready = !changing && favouriteStatus(model)
    // Adds to the screen's own busy state rather than replacing it.
    val outer = LocalBusy.current
    CompositionLocalProvider(LocalBusy provides (outer || !ready)) {
        if (!state.listUnavailable) FavouriteList(model)
    }
    if (!changing) return
    key(state.editing != null) {
        GarageSheet(onDismiss = model::dismiss, modifier = Modifier.testTag("favourite-sheet")) {
            SectionHeader(stringResource(R.string.work_favourites_title))
            val sheetReady = favouriteStatus(model)
            CompositionLocalProvider(LocalBusy provides (outer || state.busy || !sheetReady)) { favouriteChange(model) }
            DismissAction(model)
        }
    }
}

/**
 * Cancel follows [FavouriteModel.dismiss], not the screen's busy state: it stays usable during a Retry-After or an
 * unrelated request, and is off only while this sheet's own write is in flight.
 */
@Composable
private fun DismissAction(model: FavouriteModel) {
    CompositionLocalProvider(LocalBusy provides !model.state.dismissible) {
        Action(R.string.work_cancel, Style.Link, onClick = model::dismiss)
    }
}

/** The edit form or the removal confirmation; false when neither is open. */
@Composable
private fun favouriteChange(model: FavouriteModel): Boolean {
    val state = model.state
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
            return false
        }
    }
    return true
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
