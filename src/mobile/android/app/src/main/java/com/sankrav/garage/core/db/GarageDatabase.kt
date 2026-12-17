package com.sankrav.garage.core.db

import android.content.Context
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.withTransaction

/** `sankrav_garage.db` in the private database directory, excluded from backup and device transfer. */
@Database(entities = [IntakeDraftEntity::class, PendingOperationEntity::class], version = 1, exportSchema = true)
internal abstract class GarageDatabase : RoomDatabase() {
    abstract fun drafts(): IntakeDraftDao

    abstract fun operations(): PendingOperationDao

    companion object {
        const val NAME = "sankrav_garage.db"

        /** Builds lazily: no file is opened until the first query, which Room runs off the main thread. */
        fun open(context: Context): GarageDatabase = Room.databaseBuilder<GarageDatabase>(context, NAME).build()
    }
}

/** Runs several DAO calls atomically. JVM tests substitute an in-memory implementation. */
internal interface Transactor {
    suspend fun <R> transaction(block: suspend () -> R): R
}

internal class RoomTransactor(
    private val database: RoomDatabase,
) : Transactor {
    override suspend fun <R> transaction(block: suspend () -> R): R = database.withTransaction { block() }
}
