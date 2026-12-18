package com.sankrav.garage

import android.app.Application
import com.sankrav.garage.core.notifications.PushHost
import com.sankrav.garage.core.notifications.PushRegistration

internal class GarageApplication :
    Application(),
    PushHost {
    val services: GarageServices by lazy { GarageServices(this) }

    override val push: PushRegistration get() = services.push

    override suspend fun startServices() = services.start()
}
