package com.sankrav.garage.core.alerts

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace

/** Staff alerts of the active workspace (SPEC 4.7). The server already limits them to what this person may see. */
internal class AlertRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) {
    suspend fun list(workspace: Workspace): StaffAlertsDto =
        session.read(workspace.epoch) { token ->
            val alerts = api.get<StaffAlertsDto>("alerts", token)
            val valid = alerts.alerts.all { it.id.matches(ID) && it.jobId.matches(ID) }
            if (!valid || alerts.unreadCount < 0) throw ProtocolFailure()
            alerts
        }

    suspend fun markRead(
        workspace: Workspace,
        alertId: String,
    ) {
        if (!alertId.matches(ID)) throw ProtocolFailure()
        session.write(workspace.epoch) { token -> api.sendNoContent(Verb.Post, "alerts/$alertId/read", token, null) }
    }

    suspend fun markAllRead(workspace: Workspace) =
        session.write(workspace.epoch) { token -> api.sendNoContent(Verb.Post, "alerts/read", token, null) }

    companion object {
        val ID = Regex("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}")
    }
}
