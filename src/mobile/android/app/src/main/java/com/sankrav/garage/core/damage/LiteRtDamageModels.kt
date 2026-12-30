package com.sankrav.garage.core.damage

import android.content.Context
import com.google.ai.edge.litert.Accelerator
import com.google.ai.edge.litert.CompiledModel
import com.google.ai.edge.litert.LiteRtException
import com.google.ai.edge.litert.TensorBuffer
import java.io.File
import java.io.IOException

/** Reads the model from the app's own files. */
internal class LiteRtDamageModels(
    private val app: Context,
) : DamageModels {
    override fun load(gpu: Boolean): DamageModel =
        guarded {
            val model = CompiledModel.create(app.assets, "$FOLDER/$FILE", options(gpu))
            val buffers = mutableListOf<TensorBuffer>()
            var loaded = false
            try {
                val inputs = model.createInputBuffers().also(buffers::addAll)
                val outputs = model.createOutputBuffers().also(buffers::addAll)
                LiteRtDamageModel(gpu, model, inputs, outputs).also { loaded = true }
            } finally {
                if (!loaded) {
                    buffers.forEach { it.close() }
                    model.close()
                }
            }
        }

    private fun options(gpu: Boolean) =
        if (gpu) {
            CompiledModel.Options(Accelerator.GPU).apply {
                // The phone's compiled GPU steps are kept, so that only the first start is slow.
                val kept = File(app.codeCacheDir, FOLDER).apply { mkdirs() }
                gpuOptions =
                    CompiledModel.GpuOptions(
                        precision = CompiledModel.GpuOptions.Precision.FP16,
                        serializationDir = kept.path,
                        modelCacheKey = "$FILE-${app.packageManager.getPackageInfo(app.packageName, 0).lastUpdateTime}",
                        serializeProgramCache = true,
                    )
            }
        } else {
            CompiledModel.Options(Accelerator.CPU).apply { cpuOptions = CompiledModel.CpuOptions(numThreads = THREADS) }
        }

    private companion object {
        const val FOLDER = "damage"
        const val FILE = "damage-fp16.tflite"
        const val THREADS = 4
    }
}

private class LiteRtDamageModel(
    override val gpu: Boolean,
    private val model: CompiledModel,
    private val inputs: List<TensorBuffer>,
    private val outputs: List<TensorBuffer>,
) : DamageModel {
    override fun run(input: FloatArray): DamageOutput =
        guarded {
            inputs[0].writeFloat(input)
            model.run(inputs, outputs)
            DamageOutput(scores = outputs[1].readFloat(), masks = outputs[2].readFloat())
        }

    override fun close() {
        (inputs + outputs).forEach { it.close() }
        model.close()
    }
}

private inline fun <T> guarded(block: () -> T): T =
    try {
        block()
    } catch (failure: LiteRtException) {
        throw DamageUnavailable(failure)
    } catch (failure: IOException) {
        throw DamageUnavailable(failure)
    }
