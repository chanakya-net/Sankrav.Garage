package com.sankrav.garage.core.staff

import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_CREATED
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.Verb
import com.sankrav.garage.core.api.WorkshopDto
import com.sankrav.garage.core.api.WorkshopRole
import com.sankrav.garage.core.api.jsonOf
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.documents.DocumentSettingsDto

/** Owner settings for one workspace (Screen 16). Every reply is checked to belong to this workshop. */
internal class StaffRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    val workspace: Workspace,
) {
    private val workshopId = workspace.workshop.workshopId
    private val base = "workshops/$workshopId"

    suspend fun profile(): WorkshopDto =
        session.read(workspace.epoch) { token ->
            api.get<WorkshopDto>(base, token).also { if (it.id != workshopId) throw ProtocolFailure() }
        }

    /** Sends the profile exactly as read, with only the ageing threshold changed. */
    suspend fun saveAgeing(
        profile: WorkshopDto,
        days: Int,
    ): WorkshopDto {
        val body =
            WorkshopUpdateRequest(profile.name, profile.phone, profile.address, profile.timeZone, profile.documentLanguage, days)
        return session.write(workspace.epoch) { token ->
            val sent = api.send<WorkshopDto>(Verb.Patch, base, token, jsonOf(body))
            if (sent.status != HTTP_OK || sent.value.id != workshopId || sent.value.jobAgeingDays != days) throw ProtocolFailure()
            sent.value
        }
    }

    suspend fun members(): List<WorkshopMemberDto> = session.read(workspace.epoch) { token -> api.get("$base/members", token) }

    suspend fun invitations(): List<StaffInvitationDto> =
        session.read(workspace.epoch) { token ->
            api.get<List<StaffInvitationDto>>("$base/invitations", token).also { list ->
                if (list.any { it.workshopId != workshopId }) throw ProtocolFailure()
            }
        }

    /** Not idempotent: after a lost reply the caller re-reads the invitation list instead of sending again. */
    suspend fun invite(
        email: String,
        role: WorkshopRole,
    ): StaffInvitationDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<StaffInvitationDto>(Verb.Post, "$base/invitations", token, jsonOf(InviteRequest(email, role)))
            if (sent.status != HTTP_CREATED || sent.value.workshopId != workshopId || sent.value.role != role) throw ProtocolFailure()
            sent.value
        }

    suspend fun withdraw(id: String) =
        session.write(workspace.epoch) { token -> api.sendNoContent(Verb.Delete, "$base/invitations/$id", token, null) }

    suspend fun changeRole(
        memberId: String,
        role: WorkshopRole,
    ): WorkshopMemberDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<WorkshopMemberDto>(Verb.Patch, "$base/members/$memberId", token, jsonOf(RoleRequest(role)))
            if (sent.status != HTTP_OK || sent.value.memberId != memberId || sent.value.role != role) throw ProtocolFailure()
            sent.value
        }

    suspend fun remove(memberId: String) =
        session.write(workspace.epoch) { token -> api.sendNoContent(Verb.Delete, "$base/members/$memberId", token, null) }

    suspend fun documentSettings(): DocumentSettingsDto =
        session.read(workspace.epoch) { token -> api.get("workshop/document-settings", token) }

    suspend fun saveDocumentSettings(settings: DocumentSettingsDto): DocumentSettingsDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<DocumentSettingsDto>(Verb.Put, "workshop/document-settings", token, jsonOf(settings))
            if (sent.status != HTTP_OK || sent.value != settings) throw ProtocolFailure()
            sent.value
        }

    suspend fun workSettings(): WorkSettingsDto = session.read(workspace.epoch) { token -> api.get("workshop/work-settings", token) }

    suspend fun saveWorkSettings(settings: WorkSettingsDto): WorkSettingsDto =
        session.write(workspace.epoch) { token ->
            val sent = api.send<WorkSettingsDto>(Verb.Put, "workshop/work-settings", token, jsonOf(settings))
            if (sent.status != HTTP_OK || sent.value != settings) throw ProtocolFailure()
            sent.value
        }
}
