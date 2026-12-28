package com.sankrav.garage.features.photos

import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.aspectRatio
import androidx.compose.foundation.layout.fillMaxSize
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.layout.ContentScale
import androidx.compose.ui.platform.testTag
import androidx.compose.ui.res.painterResource
import androidx.compose.ui.res.stringResource
import coil3.compose.AsyncImage
import com.sankrav.garage.R
import com.sankrav.garage.core.photos.imageUrl
import com.sankrav.garage.core.ui.Action
import com.sankrav.garage.core.ui.Style
import com.sankrav.garage.core.ui.retryCountdown
import com.sankrav.garage.theme.Scale
import com.sankrav.garage.theme.Tone
import com.sankrav.garage.theme.toneColors

internal const val PREVIEW_RATIO = 1.5f

@Composable
internal fun GalleryPreview(
    task: PhotoTask,
    item: GalleryPhoto,
    label: String,
    thumbnail: Boolean = false,
) {
    val modifier = if (thumbnail) Modifier.fillMaxSize() else Modifier.fillMaxWidth().aspectRatio(PREVIEW_RATIO)
    Box(modifier) {
        when (item) {
            is GalleryPhoto.Draft -> {
                AsyncImage(
                    model = task.preview(item.item),
                    imageLoader = task.processor.images,
                    contentDescription = label,
                    contentScale = ContentScale.Crop,
                    modifier = Modifier.fillMaxSize(),
                )
                if (!thumbnail) SavedBadge()
            }

            is GalleryPhoto.Saved -> {
                RemotePreview(task, item, label)
            }
        }
        if (item is GalleryPhoto.Draft || task.canRemove) {
            val prefix = if (thumbnail) "grid-" else ""
            Surface(
                onClick = { task.requestRemoval(item) },
                enabled = task.canRequestRemoval(item),
                modifier = Modifier.align(Alignment.BottomStart).padding(Scale.xs).testTag(prefix + "delete-photo-" + item.id),
                shape = Scale.pill,
                color = MaterialTheme.colorScheme.errorContainer,
                contentColor = MaterialTheme.colorScheme.onErrorContainer,
            ) {
                Icon(
                    painterResource(R.drawable.ic_remove_photo),
                    stringResource(item.removalLabel()),
                    Modifier.padding(Scale.sm).size(Scale.icon),
                )
            }
        }
        PhotoLocation(item.source, item.latitude, item.longitude, label, Modifier.align(Alignment.BottomEnd))
    }
}

@Composable
private fun RemotePreview(
    task: PhotoTask,
    item: GalleryPhoto.Saved,
    label: String,
) {
    val photo = item.photo
    var failed by remember(photo.previewUrl) { mutableStateOf(false) }
    if (failed) {
        Box(Modifier.fillMaxSize(), contentAlignment = Alignment.TopCenter) {
            Action(R.string.photos_retry, Style.Link, !task.loading && !retryCountdown(task.retryAt)) {
                failed = false
                task.retryRead()
            }
        }
    } else {
        AsyncImage(
            model = imageUrl(photo.previewUrl),
            imageLoader = task.processor.images,
            contentDescription = label,
            contentScale = ContentScale.Crop,
            modifier = Modifier.fillMaxSize(),
            onError = {
                failed = true
                task.broken()
            },
        )
    }
}

@Composable
private fun SavedBadge() {
    val success = toneColors(Tone.Success)
    Surface(
        Modifier.padding(Scale.sm),
        color = success.container,
        contentColor = success.content,
        shape = Scale.pill,
    ) {
        Text(
            stringResource(R.string.photos_saved_short),
            Modifier.padding(horizontal = Scale.sm, vertical = Scale.xs),
            style = MaterialTheme.typography.labelSmall,
        )
    }
}

internal fun GalleryPhoto.removalLabel() = if (this is GalleryPhoto.Draft) R.string.photos_discard else R.string.photos_details_remove

@Composable
internal fun PhotoTask.canRequestRemoval(item: GalleryPhoto): Boolean =
    !deleting && !lost && (item is GalleryPhoto.Draft || (canRemove && !retryCountdown(retryAt)))

internal fun PhotoTask.requestRemoval(item: GalleryPhoto) {
    when (item) {
        is GalleryPhoto.Draft -> discarding = item.item
        is GalleryPhoto.Saved -> if (canRemove) removalId = item.id
    }
}
