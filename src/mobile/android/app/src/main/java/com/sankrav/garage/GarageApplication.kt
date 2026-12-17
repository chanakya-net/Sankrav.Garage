package com.sankrav.garage

import android.app.Application

internal class GarageApplication : Application() {
    val services: GarageServices by lazy { GarageServices(this) }
}
