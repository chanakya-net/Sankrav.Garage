package com.sankrav.garage.core.damage

/** The model could not be loaded or run. The photo itself is fine. */
internal class DamageUnavailable(
    cause: Throwable,
) : Exception("Damage model could not run", cause)

/** A loaded model. It holds native memory until it is closed. */
internal interface DamageModel : AutoCloseable {
    val gpu: Boolean

    /** Throws [DamageUnavailable]. */
    fun run(input: FloatArray): DamageOutput
}

/** Loads the model that comes with the app. */
internal fun interface DamageModels {
    /** Throws [DamageUnavailable] and leaves nothing open. */
    fun load(gpu: Boolean): DamageModel
}
