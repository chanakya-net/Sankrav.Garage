package com.sankrav.garage.features.jobs

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import com.sankrav.garage.core.api.CustomerRepository
import com.sankrav.garage.core.api.GarageFailure
import com.sankrav.garage.core.api.JobDetailDto
import com.sankrav.garage.core.api.retryAtOf
import com.sankrav.garage.core.api.waitFor
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.customers.CustomerEditor
import com.sankrav.garage.core.customers.CustomerSheet
import com.sankrav.garage.core.customers.CustomerSheetHost
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.launch
import java.time.Instant

/** One contact editor per open job. Never seed a write from the historical intake name and phone. */
internal class JobCustomer(
    private val customers: CustomerRepository,
    private val parent: CoroutineScope,
    private val saved: () -> Unit,
) {
    private var task: CoroutineScope? = null
    private var retryAt: Instant? = null
    var loading by mutableStateOf(false)
        private set
    var editor by mutableStateOf<CustomerEditor?>(null)
        private set
    val sheet = MutableStateFlow<CustomerSheet?>(null)

    fun clear() {
        task?.cancel()
        task = null
        editor = null
        sheet.value = null
        loading = false
        retryAt = null
    }

    fun open(
        workspace: Workspace,
        job: JobDetailDto,
        failed: (Problem) -> Unit,
    ) {
        if (loading || sheet.value != null) return
        val scope = task ?: CoroutineScope(parent.coroutineContext + Job(parent.coroutineContext[Job])).also { task = it }
        loading = true
        scope.launch {
            try {
                waitFor(retryAt)
                val contact = customers.get(workspace, job.customerId)
                if (task !== scope) return@launch
                val handler = CustomerEditor(customers, workspace, scope, sheet) { if (task === scope) saved() }
                editor = handler
                // Editing a contact from a job never transfers a vehicle.
                handler.editCustomer(contact.copy(vehicles = emptyList()))
            } catch (failure: GarageFailure) {
                if (task === scope) {
                    retryAt = retryAtOf(failure)
                    failed(problemOf(failure))
                }
            } finally {
                if (task === scope) loading = false
            }
        }
    }
}

@Composable
internal fun JobCustomerSheet(
    contact: JobCustomer,
    workshop: String,
) {
    val editor = contact.editor ?: return
    val sheet by contact.sheet.collectAsStateWithLifecycle()
    CustomerSheetHost(sheet, editor, workshop)
}
