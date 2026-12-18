package com.sankrav.garage.core.db

import android.content.Context
import androidx.room.AutoMigration
import androidx.room.Database
import androidx.room.Room
import androidx.room.RoomDatabase
import androidx.room.migration.AutoMigrationSpec
import androidx.room.withTransaction
import androidx.sqlite.SQLiteConnection
import androidx.sqlite.execSQL
import com.sankrav.garage.core.outbox.OutboxDao
import com.sankrav.garage.core.outbox.OutboxItem

/** `sankrav_garage.db` in the private database directory, excluded from backup and device transfer. */
@Database(
    entities = [IntakeDraftEntity::class, PendingOperationEntity::class, OutboxItem::class],
    version = 4,
    exportSchema = true,
    autoMigrations = [
        AutoMigration(from = 3, to = 4),
        AutoMigration(from = 1, to = 2),
        AutoMigration(from = 2, to = 3, spec = RetryDeadlineMigration::class),
    ],
)
internal abstract class GarageDatabase : RoomDatabase() {
    abstract fun drafts(): IntakeDraftDao

    abstract fun operations(): PendingOperationDao

    abstract fun outbox(): OutboxDao

    companion object {
        const val NAME = "sankrav_garage.db"

        /** Builds lazily: no file is opened until the first query, which Room runs off the main thread. */
        fun open(context: Context): GarageDatabase = Room.databaseBuilder<GarageDatabase>(context, NAME).build()
    }
}

/** v2 kept a single deadline. Preserve any outstanding server cooldown across the upgrade. */
internal class RetryDeadlineMigration : AutoMigrationSpec {
    override fun onPostMigrate(connection: SQLiteConnection) {
        connection.execSQL(
            "UPDATE outbox_items SET server_retry_at_epoch_ms = next_retry_at_epoch_ms " +
                "WHERE next_retry_at_epoch_ms IS NOT NULL",
        )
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
