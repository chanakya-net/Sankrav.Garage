package com.sankrav.garage.features.photos

import androidx.camera.compose.CameraXViewfinder
import androidx.camera.core.Camera
import androidx.camera.core.SurfaceRequest
import androidx.camera.core.ZoomState
import androidx.compose.foundation.gestures.detectTransformGestures
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.padding
import androidx.compose.material3.FilledTonalButton
import androidx.compose.material3.FilledTonalIconButton
import androidx.compose.material3.Icon
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.contentDescription
import androidx.compose.ui.semantics.semantics
import androidx.lifecycle.Observer
import androidx.lifecycle.compose.LocalLifecycleOwner
import com.sankrav.garage.R
import com.sankrav.garage.theme.Scale
import java.util.Locale

@Composable
internal fun ZoomViewfinder(
    surface: SurfaceRequest,
    camera: Camera?,
    enabled: Boolean,
) {
    val owner = LocalLifecycleOwner.current
    val source = camera?.cameraInfo?.zoomState
    var zoom by remember(source) { mutableStateOf(source?.value) }
    DisposableEffect(source, owner) {
        val observer = Observer<ZoomState> { zoom = it }
        source?.observe(owner, observer)
        onDispose { source?.removeObserver(observer) }
    }
    Box(Modifier.fillMaxSize(), contentAlignment = Alignment.BottomCenter) {
        CameraXViewfinder(
            surfaceRequest = surface,
            modifier =
                Modifier.fillMaxSize().testTag("camera-preview").pointerInput(camera, enabled) {
                    if (camera == null || !enabled) return@pointerInput
                    detectTransformGestures { _, _, factor, _ ->
                        val state = source?.value ?: return@detectTransformGestures
                        val ratio = (state.zoomRatio * factor).coerceIn(state.minZoomRatio, state.maxZoomRatio)
                        if (ratio != state.zoomRatio) camera.cameraControl.setZoomRatio(ratio)
                    }
                },
        )
        val state = zoom
        if (camera != null && state != null && state.maxZoomRatio > state.minZoomRatio) {
            ZoomButtons(state, enabled) { camera.cameraControl.setZoomRatio(it) }
        }
    }
}

@Composable
private fun ZoomButtons(
    state: ZoomState,
    enabled: Boolean,
    setZoom: (Float) -> Unit,
) {
    val ratio = state.zoomRatio
    val value = String.format(Locale.ROOT, "%.1f×", ratio)
    val reset = stringResource(R.string.photos_reset_zoom)
    val decrease = stringResource(R.string.photos_zoom_out)
    val increase = stringResource(R.string.photos_zoom_in)
    Row(Modifier.padding(Scale.sm), verticalAlignment = Alignment.CenterVertically) {
        FilledTonalIconButton(
            onClick = { setZoom((ratio - 0.5f).coerceAtLeast(state.minZoomRatio)) },
            enabled = enabled && ratio > state.minZoomRatio,
        ) { Icon(painterResource(R.drawable.ic_minus), decrease) }
        FilledTonalButton(
            onClick = { setZoom(1f) },
            enabled = enabled,
            modifier = Modifier.testTag("camera-zoom").semantics { contentDescription = "$reset, $value" },
        ) { Text(value) }
        FilledTonalIconButton(
            onClick = { setZoom((ratio + 0.5f).coerceAtMost(state.maxZoomRatio)) },
            enabled = enabled && ratio < state.maxZoomRatio,
        ) { Icon(painterResource(R.drawable.ic_add), increase) }
    }
}
