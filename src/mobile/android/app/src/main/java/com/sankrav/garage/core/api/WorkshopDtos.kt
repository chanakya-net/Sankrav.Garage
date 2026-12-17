package com.sankrav.garage.core.api

import kotlinx.serialization.Serializable
import java.time.Instant

@Serializable
internal data class WorkshopDto(
    val id: String,
    val name: String,
    val phone: String,
    val address: String,
    val timeZone: String,
    val documentLanguage: String,
    @Serializable(with = InstantSerializer::class)
    val createdAt: Instant,
    val jobAgeingDays: Int,
)

@Serializable
internal class CreateWorkshopResponse(
    val workshop: WorkshopDto,
    val session: AuthSessionResponse,
)

@Serializable
internal class WorkshopProfileRequest(
    val name: String,
    val phone: String,
    val address: String,
    val requestKey: String,
)
