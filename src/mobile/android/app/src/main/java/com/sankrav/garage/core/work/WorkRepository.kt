package com.sankrav.garage.core.work

import com.sankrav.garage.core.api.ApiCall
import com.sankrav.garage.core.api.ApiResponse
import com.sankrav.garage.core.api.GarageApi
import com.sankrav.garage.core.api.HTTP_CREATED
import com.sankrav.garage.core.api.HTTP_OK
import com.sankrav.garage.core.api.JobWorkStatus
import com.sankrav.garage.core.api.JsonBody
import com.sankrav.garage.core.api.ProtocolFailure
import com.sankrav.garage.core.api.garageJson
import com.sankrav.garage.core.auth.SessionCoordinator
import com.sankrav.garage.core.auth.Workspace
import com.sankrav.garage.core.db.CommandType
import com.sankrav.garage.core.db.OperationJournal
import com.sankrav.garage.core.db.PendingOperation
import com.sankrav.garage.core.db.Submission
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.jsonObject
import kotlinx.serialization.json.jsonPrimitive

internal class WorkRepository(
    private val api: GarageApi,
    private val session: SessionCoordinator,
    private val journal: OperationJournal,
    val workspace: Workspace,
    val jobId: String,
) {
    suspend fun load(): JobWorkDto = session.read(workspace.epoch) { token -> verified(api.get<JobWorkDto>("jobs/$jobId/work", token)) }

    suspend fun pending(): List<PendingOperation> =
        withContext(Dispatchers.IO) {
            journal.pendingWork(workspace.scope, jobId)
        }

    suspend fun forget(id: String) = journal.discard(workspace.scope, id)

    suspend fun execute(
        command: WorkCommand,
        retry: Boolean,
    ): Submission<JobWorkDto> {
        val op = command.operation ?: return Submission.Confirmed(send(command, command.body))
        return withContext(Dispatchers.IO) {
            val sendOnce: suspend (String) -> JobWorkDto = { body -> send(command, body) }
            if (retry) {
                journal.retry(workspace.scope, op.id, sendOnce) { true } ?: throw ProtocolFailure()
            } else {
                journal.submit(workspace.scope, op, sendOnce, { true })
            }
        }
    }

    private suspend fun send(
        command: WorkCommand,
        body: String?,
    ): JobWorkDto =
        session.write(workspace.epoch) { token ->
            val call = ApiCall(command.verb, command.path, token, body?.let(::JsonBody), deadline = command.deadline)
            val reply = api.exchange(call)
            when {
                command.document -> {
                    document(command, reply)
                }

                else -> {
                    if (reply.status != HTTP_OK) throw ProtocolFailure()
                    val work = verified(api.decode<JobWorkDto>(reply.body))
                    if (command.delivery && work.workStatus != JobWorkStatus.Delivered) throw ProtocolFailure()
                    if (command.operation?.type == CommandType.WorkEntry && !work.matchesEntry(command, workspace.memberId)) {
                        throw ProtocolFailure()
                    }
                    work
                }
            }
        }

    private fun verified(work: JobWorkDto): JobWorkDto {
        if (work.jobId != jobId || work.revision < 0 || work.workStatus == JobWorkStatus.Unknown) throw ProtocolFailure()
        return work
    }

    private fun document(
        command: WorkCommand,
        reply: ApiResponse,
    ): JobWorkDto {
        val result = api.decode<WorkDocumentResult>(reply.body)
        val document = result.document
        val operation = command.operation ?: throw ProtocolFailure()
        val language =
            garageJson
                .parseToJsonElement(operation.body)
                .jsonObject["language"]
                ?.jsonPrimitive
                ?.content
        if (reply.status != (if (result.replayed) HTTP_OK else HTTP_CREATED)) throw ProtocolFailure()
        if (document.jobId != jobId || document.kind != operation.type.name || document.language != language ||
            document.id.isBlank() || document.version < 1
        ) {
            throw ProtocolFailure()
        }
        return verified(result.work)
    }
}

internal fun JobWorkDto.matchesEntry(
    command: WorkCommand,
    memberId: String,
): Boolean {
    val op = command.operation ?: return false
    val line = lines.singleOrNull { it.id == op.targetId?.substringAfter('/') } ?: return false
    val entry = line.entries.singleOrNull { it.id == op.id } ?: return false
    val body = garageJson.parseToJsonElement(op.body).jsonObject
    return entry.lineId == line.id && entry.memberId == memberId && entry.kind == body["kind"]?.jsonPrimitive?.content &&
        entry.quantity == body["quantity"]?.jsonPrimitive?.content
}
