package com.sankrav.garage.features.intake

import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.FlowRow
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.lazy.LazyColumn
import androidx.compose.foundation.lazy.LazyListScope
import androidx.compose.foundation.lazy.items
import androidx.compose.foundation.text.KeyboardOptions
import androidx.compose.material3.ButtonDefaults
import androidx.compose.material3.HorizontalDivider
import androidx.compose.material3.Icon
import androidx.compose.material3.LinearProgressIndicator
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.OutlinedButton
import androidx.compose.material3.Text
import androidx.compose.material3.TextButton
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.remember
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.focus.FocusRequester
import androidx.compose.ui.focus.focusRequester
import androidx.compose.ui.platform.LocalFocusManager
import androidx.compose.ui.platform.LocalSoftwareKeyboardController
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.heading
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.input.ImeAction
import com.sankrav.garage.R
import com.sankrav.garage.core.api.CustomerDto
import com.sankrav.garage.core.api.VehicleDto
import com.sankrav.garage.core.customers.CustomerLimits
import com.sankrav.garage.core.customers.textOf
import com.sankrav.garage.core.text.PhoneFormat
import com.sankrav.garage.core.ui.EmptyState
import com.sankrav.garage.core.ui.ErrorState
import com.sankrav.garage.core.ui.FieldSpec
import com.sankrav.garage.core.ui.GarageTextField
import com.sankrav.garage.core.ui.ListSkeleton
import com.sankrav.garage.core.ui.NoticeBanner
import com.sankrav.garage.core.ui.PlateBadge
import com.sankrav.garage.core.ui.secondsUntil
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone

/**
 * Screen 8: find the customer, then tap the vehicle. Customers who share a phone are separate entries, each with its
 * own plates. New customer stays at the bottom, in thumb reach.
 */
@Composable
internal fun PickerPane(
    state: IntakeState,
    actions: IntakeActions,
    title: @Composable () -> Unit,
) {
    Column(Modifier.fillMaxSize()) {
        title()
        Column(Modifier.padding(horizontal = Scale.gap), verticalArrangement = Arrangement.spacedBy(Scale.sm)) {
            if (!state.selected && state.restored && !state.frozen) {
                NoticeBanner(
                    message = stringResource(R.string.intake_draft_restored),
                    tone = Tone.Info,
                    actionLabel = stringResource(R.string.intake_discard_draft),
                    onAction = actions::startOver,
                )
            }
            SearchField(state, actions)
        }
        Box(Modifier.fillMaxWidth().height(Scale.xs)) {
            if (state.search.loading) LinearProgressIndicator(Modifier.fillMaxWidth())
        }
        Box(Modifier.weight(1f).fillMaxWidth()) { Results(state, actions) }
        HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        OutlinedButton(
            onClick = actions::newCustomer,
            modifier =
                Modifier
                    .fillMaxWidth()
                    .padding(Scale.gap)
                    .heightIn(min = Scale.control)
                    .testTag("new-customer"),
            enabled = !state.loading,
            shape = Scale.corner,
        ) { Text(stringResource(R.string.intake_new_customer), style = MaterialTheme.typography.labelLarge) }
    }
}

@Composable
private fun SearchField(
    state: IntakeState,
    actions: IntakeActions,
) {
    val focus = LocalFocusManager.current
    val requester = remember { FocusRequester() }
    val keyboard = LocalSoftwareKeyboardController.current
    // The picker can also be a companion pane while the user edits vehicle details.
    LaunchedEffect(state.step, state.loading) {
        if (state.step == IntakeStep.Pick && !state.loading && requester.requestFocus()) {
            keyboard?.show()
        }
    }
    GarageTextField(
        value = state.search.query,
        onValueChange = actions::search,
        spec =
            FieldSpec(
                label = stringResource(R.string.intake_search_label),
                supporting = stringResource(R.string.intake_search_placeholder),
                keyboard = KeyboardOptions(imeAction = ImeAction.Search),
                onImeAction = { focus.clearFocus() },
                enabled = !state.loading,
            ),
        modifier = Modifier.focusRequester(requester).testTag("customer-search"),
    )
}

@Composable
private fun Results(
    state: IntakeState,
    actions: IntakeActions,
) {
    val search = state.search
    val failure = search.failure
    when {
        failure != null -> {
            val wait = secondsUntil(search.retryAt)
            ErrorState(
                title = textOf(failure),
                retryLabel = stringResource(R.string.app_retry),
                onRetry = actions::retrySearch,
                body = if (wait > 0L) stringResource(R.string.error_retry_after_seconds, wait.toString()) else null,
            )
        }

        search.query.isBlank() -> {
            Hint(stringResource(R.string.intake_search_hint))
        }

        search.results.isEmpty() && !search.searched -> {
            ListSkeleton(stringResource(R.string.app_loading), rows = SKELETON_ROWS)
        }

        search.results.isEmpty() -> {
            EmptyState(title = stringResource(R.string.intake_no_matches))
        }

        else -> {
            LazyColumn(Modifier.fillMaxSize().testTag("customer-results")) {
                search.results.forEachIndexed { index, customer -> customerBlock(index, customer, state, actions) }
                if (search.capped) {
                    item(key = "cap") {
                        Hint(stringResource(R.string.intake_result_limit_hint, CustomerLimits.RESULTS.toString()))
                    }
                }
            }
        }
    }
}

private fun LazyListScope.customerBlock(
    index: Int,
    customer: CustomerDto,
    state: IntakeState,
    actions: IntakeActions,
) {
    item(key = "customer:" + customer.id, contentType = "customer") {
        CustomerHeader(customer, divider = index > 0, onEdit = { actions.editCustomer(customer) })
    }
    items(customer.vehicles, key = { "vehicle:" + it.id }, contentType = { "vehicle" }) { vehicle ->
        VehicleRow(vehicle, selected = state.draft?.vehicleId == vehicle.id, enabled = !state.frozen) { actions.pick(customer, vehicle) }
    }
    item(key = "add:" + customer.id, contentType = "add") {
        Column(Modifier.padding(horizontal = Scale.sm)) {
            if (customer.vehicles.isEmpty()) {
                Text(
                    stringResource(R.string.intake_no_vehicles),
                    modifier = Modifier.padding(horizontal = Scale.sm),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            TextButton(
                onClick = { actions.addVehicle(customer) },
                modifier = Modifier.heightIn(min = Scale.target).testTag("add-vehicle"),
            ) { Text(stringResource(R.string.intake_add_vehicle), style = MaterialTheme.typography.labelLarge) }
        }
    }
}

@Composable
private fun CustomerHeader(
    customer: CustomerDto,
    divider: Boolean,
    onEdit: () -> Unit,
) {
    Column {
        if (divider) HorizontalDivider(thickness = Scale.divider, color = MaterialTheme.colorScheme.outlineVariant)
        FlowRow(
            modifier = Modifier.fillMaxWidth().padding(start = Scale.gap, end = Scale.xs, top = Scale.field),
            horizontalArrangement = Arrangement.SpaceBetween,
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            Column(Modifier.padding(end = Scale.sm)) {
                Text(
                    customer.name,
                    modifier = Modifier.semantics { heading() },
                    style = MaterialTheme.typography.titleMedium,
                    color = MaterialTheme.colorScheme.onSurface,
                )
                Text(
                    PhoneFormat.group(customer.phone),
                    style = MaterialTheme.typography.bodyMedium,
                    color = MaterialTheme.colorScheme.onSurfaceVariant,
                )
            }
            TextButton(
                onClick = onEdit,
                modifier = Modifier.heightIn(min = Scale.target).testTag("edit-customer"),
                colors = ButtonDefaults.textButtonColors(contentColor = MaterialTheme.colorScheme.onSurfaceVariant),
            ) { Text(stringResource(R.string.intake_edit_customer), style = MaterialTheme.typography.labelLarge) }
        }
    }
}

/** The plate leads; the whole row is the target. The selected vehicle sits on a tonal surface. */
@Composable
private fun VehicleRow(
    vehicle: VehicleDto,
    selected: Boolean,
    enabled: Boolean,
    onPick: () -> Unit,
) {
    val scheme = MaterialTheme.colorScheme
    Row(
        modifier =
            Modifier
                .fillMaxWidth()
                .heightIn(min = Scale.control)
                .background(if (selected) scheme.secondaryContainer else scheme.surface)
                .clickable(enabled = enabled, role = Role.Button, onClick = onPick)
                .padding(horizontal = Scale.gap, vertical = Scale.sm)
                .testTag("pick-vehicle"),
        verticalAlignment = Alignment.CenterVertically,
        horizontalArrangement = Arrangement.spacedBy(Scale.field),
    ) {
        FlowRow(
            modifier = Modifier.weight(1f),
            horizontalArrangement = Arrangement.spacedBy(Scale.field),
            verticalArrangement = Arrangement.spacedBy(Scale.xs),
            itemVerticalAlignment = Alignment.CenterVertically,
        ) {
            PlateBadge(vehicle.registrationNumber)
            vehicle.makeModel?.let {
                Text(
                    it,
                    style = MaterialTheme.typography.bodyLarge,
                    color = if (selected) scheme.onSecondaryContainer else scheme.onSurface,
                )
            }
        }
        Icon(painterResource(R.drawable.ic_chevron_right), contentDescription = null, tint = scheme.onSurfaceVariant)
    }
}

@Composable
private fun Hint(text: String) {
    Text(
        text,
        modifier = Modifier.padding(horizontal = Scale.gap, vertical = Scale.field),
        style = MaterialTheme.typography.bodyMedium,
        color = MaterialTheme.colorScheme.onSurfaceVariant,
    )
}

private const val SKELETON_ROWS = 3
