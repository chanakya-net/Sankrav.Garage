package com.sankrav.garage.core.api

import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import kotlinx.serialization.json.JsonNull
import kotlinx.serialization.json.JsonObject
import kotlinx.serialization.json.JsonPrimitive
import java.time.LocalDate

internal class JobRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
) {
    suspend fun list(
        workspace: Workspace,
        filter: JobFilter,
    ): JobBookDto = session.read(workspace.epoch) { token -> api.get<JobBookDto>("jobs", token, query(filter)) }

    suspend fun get(
        workspace: Workspace,
        jobId: String,
    ): JobDetailDto = session.read(workspace.epoch) { token -> api.get<JobDetailDto>("jobs/$jobId", token) }

    suspend fun assignees(workspace: Workspace): List<JobAssigneeDto> =
        session.read(workspace.epoch) { token -> api.get<List<JobAssigneeDto>>("jobs/assignees", token) }

    suspend fun history(
        workspace: Workspace,
        jobId: String,
    ): List<JobEventDto> = session.read(workspace.epoch) { token -> api.get<List<JobEventDto>>("jobs/$jobId/history", token) }

    suspend fun messages(
        workspace: Workspace,
        jobId: String,
    ): JobMessagesDto = session.read(workspace.epoch) { token -> api.get<JobMessagesDto>("jobs/$jobId/messages", token) }

    /** Asks for a WhatsApp message to the customer. The server chooses the number and the text. */
    suspend fun sendMessage(
        workspace: Workspace,
        jobId: String,
        request: SendJobMessageRequest,
    ): JobMessagesDto {
        val body = jsonOf(request)
        return session.write(workspace.epoch) { token ->
            api.send<JobMessagesDto>(Verb.Post, "jobs/$jobId/messages", token, body).value
        }
    }

    /** Stops a message that is still held back, before it reaches the customer. */
    suspend fun stopMessage(
        workspace: Workspace,
        jobId: String,
        messageId: String,
    ): JobMessagesDto =
        session.write(workspace.epoch) { token ->
            api.send<JobMessagesDto>(Verb.Post, "jobs/$jobId/messages/$messageId/stop", token, null).value
        }

    /**
     * Sends a frozen POST jobs body byte for byte. 201 is a first save and 200 a replay of the same request key.
     * Use IntakeSubmitter, which journals the body before sending.
     */
    suspend fun open(
        workspace: Workspace,
        frozenBody: String,
    ): Sent<JobDetailDto> =
        session.write(workspace.epoch) { token ->
            val response = api.exchange(ApiCall(Verb.Post, "jobs", token, JsonBody(frozenBody)))
            if (response.status != HTTP_CREATED && response.status != HTTP_OK) throw ProtocolFailure()
            Sent(response.status, api.decode<JobDetailDto>(response.body))
        }

    suspend fun changeIntake(
        workspace: Workspace,
        jobId: String,
        expectedRevision: Int,
        intake: JobIntakeDto,
        expectedHandover: LocalDate?,
    ): JobDetailDto {
        val body = jsonOf(ChangeJobIntakeRequest(expectedRevision, intake, expectedHandover))
        return session.write(workspace.epoch) { token ->
            api.send<JobDetailDto>(Verb.Patch, "jobs/$jobId/intake", token, body).value
        }
    }

    /** A status move omits [delayReason] so it never overwrites another person's delay reason. */
    suspend fun changeStatus(
        workspace: Workspace,
        jobId: String,
        expectedRevision: Int,
        status: JobWorkStatus,
        delayReason: JobDelayReason? = null,
    ): JobDetailDto {
        val body = jsonOf(ChangeJobStatusRequest(expectedRevision, status, delayReason))
        return session.write(workspace.epoch) { token ->
            api.send<JobDetailDto>(Verb.Post, "jobs/$jobId/status", token, body).value
        }
    }

    /** Assigns [memberId], or unassigns with an explicit null. */
    suspend fun assign(
        workspace: Workspace,
        jobId: String,
        expectedRevision: Int,
        memberId: String?,
    ): JobDetailDto {
        val body =
            JsonObject(
                mapOf("expectedRevision" to JsonPrimitive(expectedRevision), "memberId" to (memberId?.let(::JsonPrimitive) ?: JsonNull)),
            )
        return session.write(workspace.epoch) { token ->
            api.send<JobDetailDto>(Verb.Put, "jobs/$jobId/assignment", token, body).value
        }
    }

    companion object {
        const val SEARCH_LIMIT = 100

        /** Singular `status` with comma-separated names; `assigned=me` only when filtering; empty search omitted. */
        fun query(filter: JobFilter): Map<String, String> {
            val query = linkedMapOf<String, String>()
            filter.statuses?.takeIf { it.isNotEmpty() }?.let { statuses ->
                query["status"] = JobWorkStatus.entries.filter { it in statuses && it != JobWorkStatus.Unknown }.joinToString(",")
            }
            if (filter.assignedToMe) query["assigned"] = "me"
            filter.search
                .trim()
                .take(SEARCH_LIMIT)
                .takeIf { it.isNotEmpty() }
                ?.let { query["search"] = it }
            return query
        }

        fun freeze(request: OpenJobRequest): String = garageJson.encodeToString(OpenJobRequest.serializer(), request)
    }
}
