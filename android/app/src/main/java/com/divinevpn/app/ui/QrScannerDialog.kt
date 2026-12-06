package com.divinevpn.app.ui

import android.Manifest
import android.content.Context
import android.content.ContextWrapper
import android.content.pm.PackageManager
import android.graphics.BitmapFactory
import android.net.Uri
import android.util.Size
import androidx.activity.compose.BackHandler
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.camera.core.Camera
import androidx.camera.core.CameraSelector
import androidx.camera.core.ImageAnalysis
import androidx.camera.core.ImageProxy
import androidx.camera.core.Preview
import androidx.camera.core.resolutionselector.ResolutionSelector
import androidx.camera.core.resolutionselector.ResolutionStrategy
import androidx.camera.lifecycle.ProcessCameraProvider
import androidx.camera.view.PreviewView
import androidx.compose.foundation.BorderStroke
import androidx.compose.foundation.background
import androidx.compose.foundation.border
import androidx.compose.foundation.layout.*
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material.icons.Icons
import androidx.compose.material.icons.filled.Cameraswitch
import androidx.compose.material.icons.filled.Close
import androidx.compose.material.icons.filled.FlashlightOff
import androidx.compose.material.icons.filled.FlashlightOn
import androidx.compose.material.icons.filled.PhotoLibrary
import androidx.compose.material.icons.filled.QrCodeScanner
import androidx.compose.material3.*
import androidx.compose.runtime.*
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalView
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextAlign
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.sp
import androidx.compose.ui.viewinterop.AndroidView
import androidx.core.content.ContextCompat
import androidx.lifecycle.LifecycleOwner
import androidx.lifecycle.findViewTreeLifecycleOwner
import com.divinevpn.app.parser.QrCodeCodec
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean

private tailrec fun Context.findLifecycleOwner(): LifecycleOwner? = when (this) {
    is LifecycleOwner -> this
    is ContextWrapper -> baseContext.findLifecycleOwner()
    else -> null
}

@Composable
fun QrScannerDialog(
    onScanned: (String) -> Unit,
    onDismiss: () -> Unit
) {
    val context = LocalContext.current
    val hostView = LocalView.current
    val lifecycleOwner = remember(context, hostView) {
        hostView.findViewTreeLifecycleOwner() ?: context.findLifecycleOwner()
    }
    val activityContext = remember(lifecycleOwner, context) {
        (lifecycleOwner as? Context) ?: context
    }

    var hasCameraPermission by remember {
        mutableStateOf(
            ContextCompat.checkSelfPermission(context, Manifest.permission.CAMERA) == PackageManager.PERMISSION_GRANTED
        )
    }
    var useFrontCamera by remember { mutableStateOf(false) }
    var torchEnabled by remember { mutableStateOf(false) }
    var scanError by remember { mutableStateOf<String?>(null) }
    var cameraRef by remember { mutableStateOf<Camera?>(null) }
    val delivered = remember { AtomicBoolean(false) }
    val analysisExecutor = remember { Executors.newSingleThreadExecutor() }

    val previewView = remember(activityContext) {
        PreviewView(activityContext).apply {
            implementationMode = PreviewView.ImplementationMode.COMPATIBLE
            scaleType = PreviewView.ScaleType.FILL_CENTER
        }
    }

    BackHandler(onBack = onDismiss)

    DisposableEffect(Unit) {
        onDispose {
            analysisExecutor.shutdown()
        }
    }

    val permissionLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.RequestPermission()
    ) { granted ->
        hasCameraPermission = granted
        scanError = if (granted) null else "Camera permission denied. Tap Allow Camera or pick a QR image from gallery."
    }

    val galleryLauncher = rememberLauncherForActivityResult(
        ActivityResultContracts.GetContent()
    ) { uri: Uri? ->
        if (uri == null) return@rememberLauncherForActivityResult
        val decoded = decodeQrFromUri(context, uri)
        if (!decoded.isNullOrBlank()) {
            if (delivered.compareAndSet(false, true)) {
                onScanned(decoded)
            }
        } else {
            scanError = "No valid QR code found in the selected image."
        }
    }

    LaunchedEffect(Unit) {
        if (!hasCameraPermission) {
            permissionLauncher.launch(Manifest.permission.CAMERA)
        }
    }

    DisposableEffect(hasCameraPermission, useFrontCamera, lifecycleOwner) {
        if (!hasCameraPermission) {
            return@DisposableEffect onDispose { }
        }
        if (lifecycleOwner == null) {
            scanError = "Unable to attach camera to screen lifecycle. Use Pick Image below."
            return@DisposableEffect onDispose { }
        }

        var disposed = false
        var boundProvider: ProcessCameraProvider? = null
        val mainExecutor = ContextCompat.getMainExecutor(activityContext)
        val providerFuture = ProcessCameraProvider.getInstance(activityContext)

        providerFuture.addListener({
            if (disposed) return@addListener
            try {
                val provider = providerFuture.get()
                boundProvider = provider

                val hasBack = runCatching { provider.hasCamera(CameraSelector.DEFAULT_BACK_CAMERA) }.getOrDefault(false)
                val hasFront = runCatching { provider.hasCamera(CameraSelector.DEFAULT_FRONT_CAMERA) }.getOrDefault(false)
                val selector = when {
                    !useFrontCamera && hasBack -> CameraSelector.DEFAULT_BACK_CAMERA
                    useFrontCamera && hasFront -> CameraSelector.DEFAULT_FRONT_CAMERA
                    hasBack -> CameraSelector.DEFAULT_BACK_CAMERA
                    hasFront -> CameraSelector.DEFAULT_FRONT_CAMERA
                    else -> throw IllegalStateException("No usable camera found on this device.")
                }

                val preview = Preview.Builder().build().also {
                    it.surfaceProvider = previewView.surfaceProvider
                }

                val resolutionSelector = ResolutionSelector.Builder()
                    .setResolutionStrategy(
                        ResolutionStrategy(
                            Size(1280, 720),
                            ResolutionStrategy.FALLBACK_RULE_CLOSEST_HIGHER_THEN_LOWER
                        )
                    )
                    .build()

                val analysis = ImageAnalysis.Builder()
                    .setResolutionSelector(resolutionSelector)
                    .setBackpressureStrategy(ImageAnalysis.STRATEGY_KEEP_ONLY_LATEST)
                    .build().also { analyzer ->
                        analyzer.setAnalyzer(analysisExecutor) { image ->
                            analyzeQrFrame(image) { text ->
                                if (delivered.compareAndSet(false, true)) {
                                    mainExecutor.execute { onScanned(text) }
                                }
                            }
                        }
                    }

                provider.unbindAll()
                cameraRef = provider.bindToLifecycle(lifecycleOwner, selector, preview, analysis)
                scanError = null
            } catch (t: Throwable) {
                scanError = "Camera error: ${t.localizedMessage ?: t.javaClass.simpleName}. You can still pick a QR image."
            }
        }, mainExecutor)

        onDispose {
            disposed = true
            torchEnabled = false
            cameraRef = null
            runCatching { boundProvider?.unbindAll() }
        }
    }

    // Full-screen overlay avoids Dialog SurfaceView/ContextThemeWrapper camera crashes on Android OEMs
    Surface(
        color = Color(0xFF0F172A),
        modifier = Modifier.fillMaxSize()
    ) {
        Column(
            modifier = Modifier
                .fillMaxSize()
                .statusBarsPadding()
                .navigationBarsPadding()
                .padding(16.dp),
            verticalArrangement = Arrangement.spacedBy(12.dp)
        ) {
            Row(
                modifier = Modifier.fillMaxWidth(),
                horizontalArrangement = Arrangement.SpaceBetween,
                verticalAlignment = Alignment.CenterVertically
            ) {
                Row(verticalAlignment = Alignment.CenterVertically, horizontalArrangement = Arrangement.spacedBy(8.dp)) {
                    Icon(Icons.Default.QrCodeScanner, null, tint = Color(0xFF38BDF8), modifier = Modifier.size(22.dp))
                    Column {
                        Text("Scan Config QR Code", color = Color.White, fontWeight = FontWeight.Bold, fontSize = 16.sp)
                        Text("Point camera at another DivineVpn QR code", color = Color(0xFF94A3B8), fontSize = 11.5.sp)
                    }
                }
                IconButton(onClick = onDismiss) {
                    Icon(Icons.Default.Close, "Close", tint = Color.White)
                }
            }

            Box(
                modifier = Modifier
                    .fillMaxWidth()
                    .weight(1f)
                    .clip(RoundedCornerShape(16.dp))
                    .background(Color.Black),
                contentAlignment = Alignment.Center
            ) {
                if (hasCameraPermission) {
                    AndroidView(
                        modifier = Modifier.fillMaxSize(),
                        factory = { previewView }
                    )

                    Box(
                        modifier = Modifier
                            .size(230.dp)
                            .border(2.5.dp, Color(0xE6FFFFFF), RoundedCornerShape(18.dp))
                    )
                } else {
                    Column(
                        modifier = Modifier.padding(24.dp),
                        horizontalAlignment = Alignment.CenterHorizontally,
                        verticalArrangement = Arrangement.spacedBy(12.dp)
                    ) {
                        Icon(Icons.Default.QrCodeScanner, null, tint = Color(0xFF94A3B8), modifier = Modifier.size(44.dp))
                        Text(
                            "Camera permission is required to scan live QR codes.",
                            color = Color.White,
                            fontSize = 13.5.sp,
                            textAlign = TextAlign.Center
                        )
                        Button(onClick = { permissionLauncher.launch(Manifest.permission.CAMERA) }) {
                            Text("Allow Camera")
                        }
                    }
                }
            }

            scanError?.let { err ->
                Surface(
                    color = Color(0xFFFEF2F2),
                    shape = RoundedCornerShape(10.dp),
                    border = BorderStroke(1.dp, Color(0xFFFECACA))
                ) {
                    Text(
                        err,
                        color = Color(0xFFDC2626),
                        fontSize = 12.sp,
                        modifier = Modifier.fillMaxWidth().padding(horizontal = 12.dp, vertical = 8.dp)
                    )
                }
            }

            Row(horizontalArrangement = Arrangement.spacedBy(8.dp), modifier = Modifier.fillMaxWidth()) {
                OutlinedButton(
                    onClick = {
                        val next = !torchEnabled
                        torchEnabled = next
                        runCatching { cameraRef?.cameraControl?.enableTorch(next) }
                    },
                    enabled = hasCameraPermission && cameraRef?.cameraInfo?.hasFlashUnit() == true,
                    border = BorderStroke(1.dp, Color(0xFF334155)),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(
                        if (torchEnabled) Icons.Default.FlashlightOff else Icons.Default.FlashlightOn,
                        null,
                        tint = Color.White,
                        modifier = Modifier.size(16.dp)
                    )
                    Spacer(Modifier.width(5.dp))
                    Text(if (torchEnabled) "Off" else "Flash", color = Color.White, fontSize = 12.sp, maxLines = 1)
                }

                OutlinedButton(
                    onClick = {
                        torchEnabled = false
                        useFrontCamera = !useFrontCamera
                    },
                    enabled = hasCameraPermission,
                    border = BorderStroke(1.dp, Color(0xFF334155)),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.weight(1f)
                ) {
                    Icon(Icons.Default.Cameraswitch, null, tint = Color.White, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(5.dp))
                    Text("Flip", color = Color.White, fontSize = 12.sp, maxLines = 1)
                }

                Button(
                    onClick = { galleryLauncher.launch("image/*") },
                    colors = ButtonDefaults.buttonColors(containerColor = Color(0xFF0284C7), contentColor = Color.White),
                    shape = RoundedCornerShape(10.dp),
                    modifier = Modifier.weight(1.25f)
                ) {
                    Icon(Icons.Default.PhotoLibrary, null, modifier = Modifier.size(16.dp))
                    Spacer(Modifier.width(5.dp))
                    Text("Pick Image", fontSize = 12.sp, maxLines = 1)
                }
            }
        }
    }
}

private fun analyzeQrFrame(image: ImageProxy, onFound: (String) -> Unit) {
    try {
        val plane = image.planes.firstOrNull() ?: return
        val buf = plane.buffer
        val data = ByteArray(buf.remaining())
        buf.get(data)
        val decoded = QrCodeCodec.decodeFromYuv(
            yData = data,
            rowStride = plane.rowStride,
            imageWidth = image.width,
            imageHeight = image.height
        )
        if (!decoded.isNullOrBlank()) {
            onFound(decoded)
        }
    } catch (_: Exception) {
    } finally {
        image.close()
    }
}

private fun decodeQrFromUri(context: Context, uri: Uri): String? {
    return runCatching {
        val boundsOpts = BitmapFactory.Options().apply { inJustDecodeBounds = true }
        context.contentResolver.openInputStream(uri)?.use { BitmapFactory.decodeStream(it, null, boundsOpts) }
        var sample = 1
        while (boundsOpts.outWidth / sample > 1280 || boundsOpts.outHeight / sample > 1280) {
            sample *= 2
        }
        val decodeOpts = BitmapFactory.Options().apply { inSampleSize = sample }
        val bmp = context.contentResolver.openInputStream(uri)?.use {
            BitmapFactory.decodeStream(it, null, decodeOpts)
        } ?: return null

        val pixels = IntArray(bmp.width * bmp.height)
        bmp.getPixels(pixels, 0, bmp.width, 0, 0, bmp.width, bmp.height)
        val decoded = QrCodeCodec.decodeFromRgbPixels(pixels, bmp.width, bmp.height)
        bmp.recycle()
        decoded
    }.getOrNull()
}
