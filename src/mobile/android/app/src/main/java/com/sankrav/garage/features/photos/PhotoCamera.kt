package com.sankrav.garage.features.photos

import android.Manifest
import android.content.pm.PackageManager
import android.hardware.display.DisplayManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageCapture
import androidx.camera.core.ImageCaptureException
import androidx.camera.core.Preview
import androidx.camera.core.SurfaceRequest
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.lifecycle.awaitInstance
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.BoxWithConstraints
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.foundation.rememberScrollState
import androidx.compose.foundation.verticalScroll
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.DpSize
import androidx.compose.ui.unit.height
import androidx.compose.ui.window.Dialog
import androidx.compose.ui.window.DialogProperties
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.SwitchRow
import com.sankrav.garage.currentFold
import com.sankrav.garage.pane
import com.sankrav.garage.theme.Fold
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.resolveLayout
import kotlinx.coroutines.CancellationException
import kotlinx.coroutines.awaitCancellation
import java.io.ByteArrayOutputStream
import java.util.concurrent.Executor

@Composable
internal fun PhotoStage(
    close: () -> Unit,
    media: @Composable () -> Unit,
    actions: @Composable () -> Unit,
) {
    Dialog(onDismissRequest = close, properties = DialogProperties(usePlatformDefaultWidth = false, decorFitsSystemWindows = false)) {
        Surface(Modifier.fillMaxSize()) {
            PhotoPanes(currentFold(), media, actions)
        }
    }
}

@Composable
internal fun PhotoPanes(
    fold: Fold?,
    media: @Composable () -> Unit,
    actions: @Composable () -> Unit,
) {
    BoxWithConstraints(Modifier.fillMaxSize().safeDrawingPadding()) {
        val layout = resolveLayout(DpSize(maxWidth, maxHeight), fold, LocalDensity.current.fontScale, navigation = false)
        val pane = layout.companion
        if (pane != null) {
            Box(Modifier.pane(pane), contentAlignment = Alignment.Center) { media() }
            Box(Modifier.pane(layout.primary)) { actions() }
        } else {
            Column(Modifier.pane(layout.primary)) {
                Box(Modifier.fillMaxWidth().weight(1f), contentAlignment = Alignment.Center) { media() }
                Box(Modifier.heightIn(max = layout.primary.height / 2)) { actions() }
            }
        }
    }
}

@Composable
internal fun PhotoCamera(
    capture: PhotoCapture,
    pick: () -> Unit,
    location: @Composable () -> Unit,
) {
    val context = LocalContext.current
    var allowed by remember { mutableStateOf(context.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED) }
    var attempt by remember { mutableIntStateOf(0) }
    LifecycleResumeEffect(context) {
        allowed = context.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
        onPauseOrDispose { }
    }
    val ask = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) { allowed = it }
    val retry = {
        attempt++
        if (!allowed) ask.launch(Manifest.permission.CAMERA)
    }
    LaunchedEffect(capture) {
        if (!allowed && !capture.permissionAsked) {
            capture.permissionAsked = true
            ask.launch(Manifest.permission.CAMERA)
        }
    }
    val session = remember(attempt, allowed) { CameraSession() }
    if (allowed) {
        BindCamera(session)
        FollowRotation(session)
    }
    PhotoStage(
        close = { if (!capture.busy) capture.done() },
        media = {
            val surface = session.surface
            when {
                !allowed || session.failed -> Text(stringResource(R.string.photos_camera_unavailable), Modifier.padding(Scale.gap))
                surface != null -> ZoomViewfinder(surface, session.camera, !capture.busy && !capture.pickerOpen)
                else -> androidx.compose.material3.CircularProgressIndicator()
            }
        },
        actions = {
            val controller = session.shutter.takeIf { session.surface != null }
            CameraActions(capture, pick, controller, retry, location, failed = !allowed || session.failed)
        },
    )
}

private class CameraSession {
    var camera by mutableStateOf<Camera?>(null)
    var surface by mutableStateOf<SurfaceRequest?>(null)
    var shutter by mutableStateOf<ImageCapture?>(null)
    var failed by mutableStateOf(false)
    private var rotation: Int? = null
    private var bound: Pair<Preview, ImageCapture>? = null

    fun rotate(value: Int) {
        rotation = value
        bound?.let { (preview, capture) ->
            preview.targetRotation = value
            capture.targetRotation = value
        }
    }

    fun attach(cases: Pair<Preview, ImageCapture>?) {
        bound = cases
        rotation?.let(::rotate)
    }
}

/** A 180° turn keeps the configuration and the composition, so follow the display instead of reading it once. */
@Composable
private fun FollowRotation(session: CameraSession) {
    val view = LocalView.current
    DisposableEffect(view, session) {
        val displays = view.context.getSystemService(DisplayManager::class.java)
        val listener =
            object : DisplayManager.DisplayListener {
                override fun onDisplayAdded(displayId: Int) = Unit

                override fun onDisplayRemoved(displayId: Int) = Unit

                override fun onDisplayChanged(displayId: Int) {
                    val display = view.display ?: return
                    if (display.displayId == displayId) session.rotate(display.rotation)
                }
            }
        view.display?.rotation?.let(session::rotate)
        displays.registerDisplayListener(listener, null)
        onDispose { displays.unregisterDisplayListener(listener) }
    }
}

/** Hold the bound use cases above the panes so a fold only moves the viewfinder. */
@Composable
private fun BindCamera(session: CameraSession) {
    val context = LocalContext.current
    val owner = LocalLifecycleOwner.current
    LaunchedEffect(owner, session) {
        try {
            val provider = ProcessCameraProvider.awaitInstance(context)
            val preview = Preview.Builder().build()
            val shutter = ImageCapture.Builder().build()
            session.attach(preview to shutter)
            preview.setSurfaceProvider { session.surface = it }
            try {
                session.camera = provider.bindToLifecycle(owner, CameraSelector.DEFAULT_BACK_CAMERA, preview, shutter)
                session.shutter = shutter
                awaitCancellation()
            } finally {
                session.camera = null
                session.attach(null)
                session.shutter = null
                session.surface = null
                preview.setSurfaceProvider(null)
                provider.unbind(preview, shutter)
            }
        } catch (cancelled: CancellationException) {
            throw cancelled
        } catch (_: Exception) {
            session.failed = true
        }
    }
}

@Composable
internal fun CameraActions(
    capture: PhotoCapture,
    pick: () -> Unit,
    controller: ImageCapture?,
    retry: () -> Unit,
    location: @Composable () -> Unit,
    failed: Boolean = false,
) {
    val executor = LocalContext.current.mainExecutor
    val haptic = LocalHapticFeedback.current
    val enabled = !capture.busy && !capture.pickerOpen
    Column(
        Modifier.fillMaxWidth().verticalScroll(rememberScrollState()).padding(Scale.gap),
        verticalArrangement = Arrangement.spacedBy(Scale.xs),
    ) {
        if (capture.prompt == null) CategoryChoices(capture)
        capture.prompt?.let {
            Text(stringResource(R.string.photos_guide_step, (it.ordinal + 1).toString(), Prompt.entries.size.toString()))
            Text(stringResource(it.label), style = MaterialTheme.typography.titleLarge)
        }
        capture.problem?.let { Text(stringResource(it), color = MaterialTheme.colorScheme.error) }
        // CameraX takes a moment to start. Retry is only for a camera that failed or was refused.
        if (controller == null) {
            if (failed) {
                Action(R.string.photos_retry, enabled = enabled, onClick = retry)
            } else {
                Action(R.string.photos_take, enabled = false) {}
            }
        } else {
            Action(R.string.photos_take, enabled = enabled) {
                haptic.performHapticFeedback(HapticFeedbackType.Confirm)
                shoot(controller, capture, executor)
            }
            SwitchRow(stringResource(R.string.photos_flash), capture.flash, { capture.flash = it }, enabled = enabled)
        }
        Action(R.string.photos_gallery, Style.Secondary, enabled, onClick = pick)
        if (capture.prompt != null) Action(R.string.photos_guide_skip, Style.Link, enabled, onClick = capture::next)
        Action(R.string.photos_guide_done, Style.Link, enabled, onClick = capture::done)
        location()
    }
}

private fun shoot(
    controller: ImageCapture,
    capture: PhotoCapture,
    executor: Executor,
) {
    if (!capture.shutter()) return
    val output = ByteArrayOutputStream()
    try {
        controller.flashMode = if (capture.flash) ImageCapture.FLASH_MODE_ON else ImageCapture.FLASH_MODE_OFF
        controller.takePicture(
            ImageCapture.OutputFileOptions.Builder(output).build(),
            executor,
            object : ImageCapture.OnImageSavedCallback {
                override fun onImageSaved(outputFileResults: ImageCapture.OutputFileResults) = capture.captured(output)

                override fun onError(exception: ImageCaptureException) = capture.captured(null)
            },
        )
    } catch (_: RuntimeException) {
        capture.captured(null)
    }
}
