package com.sankrav.garage.features.photos

import android.Manifest
import android.content.pm.PackageManager
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.LifecycleStartEffect
import com.sankrav.garage.R
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.Style

@Composable
internal fun locationControls(
    task: PhotoTask,
    onEntry: Boolean = false,
): @Composable () -> Unit {
    val context = LocalContext.current
    var allowed by remember(context) {
        mutableStateOf(context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED)
    }
    val request =
        rememberLauncherForActivityResult(ActivityResultContracts.RequestMultiplePermissions()) {
            allowed = context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED
        }
    if (onEntry) {
        var asked by rememberSaveable { mutableStateOf(false) }
        LaunchedEffect(task) {
            if (!asked && !task.capture.camera && !task.capture.pickerOpen && !task.capture.choosing) {
                asked = true
                val camera = context.checkSelfPermission(Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
                val missing = missingPhotoPermissions(camera, allowed)
                if (missing.isNotEmpty()) request.launch(missing)
            }
        }
    }
    val location = task.processor.location
    var enabled by remember(location) { mutableStateOf(location.enabled()) }
    LifecycleStartEffect(location, allowed) {
        enabled = location.enabled()
        val granted = context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED
        if (allowed != granted) {
            allowed = granted
        } else if (granted) {
            location.start()
        }
        onStopOrDispose { location.stop() }
    }
    LifecycleResumeEffect(location, allowed) {
        allowed = context.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED
        val on = location.enabled()
        if (on && !enabled && allowed) location.start()
        enabled = on
        onPauseOrDispose { }
    }
    return {
        val explanation =
            when {
                !allowed -> R.string.photos_location_off_session
                !enabled -> R.string.photos_location_services_off
                else -> R.string.photos_location_why
            }
        Text(stringResource(explanation), style = MaterialTheme.typography.bodySmall, color = MaterialTheme.colorScheme.onSurfaceVariant)
        if (!allowed) {
            Action(R.string.photos_enable_location, Style.Link) {
                request.launch(arrayOf(Manifest.permission.ACCESS_COARSE_LOCATION, Manifest.permission.ACCESS_FINE_LOCATION))
            }
        }
    }
}

/** Android requires coarse and fine together. An existing approximate grant is sufficient. */
internal fun missingPhotoPermissions(
    camera: Boolean,
    location: Boolean,
): Array<String> =
    buildList {
        if (!camera) add(Manifest.permission.CAMERA)
        if (!location) {
            add(Manifest.permission.ACCESS_COARSE_LOCATION)
            add(Manifest.permission.ACCESS_FINE_LOCATION)
        }
    }.toTypedArray()
