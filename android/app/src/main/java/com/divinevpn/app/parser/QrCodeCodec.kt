package com.divinevpn.app.parser

import com.google.zxing.BarcodeFormat
import com.google.zxing.BinaryBitmap
import com.google.zxing.DecodeHintType
import com.google.zxing.EncodeHintType
import com.google.zxing.LuminanceSource
import com.google.zxing.MultiFormatReader
import com.google.zxing.PlanarYUVLuminanceSource
import com.google.zxing.RGBLuminanceSource
import com.google.zxing.common.BitMatrix
import com.google.zxing.common.GlobalHistogramBinarizer
import com.google.zxing.common.HybridBinarizer
import com.google.zxing.qrcode.QRCodeWriter
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel

object QrCodeCodec {

    fun encodeMatrix(content: String, size: Int = 512): BitMatrix {
        val hints = mapOf(
            EncodeHintType.CHARACTER_SET to "UTF-8",
            EncodeHintType.MARGIN to 2,
            EncodeHintType.ERROR_CORRECTION to ErrorCorrectionLevel.M
        )
        return QRCodeWriter().encode(content, BarcodeFormat.QR_CODE, size, size, hints)
    }

    fun decodeFromRgbPixels(pixels: IntArray, width: Int, height: Int): String? {
        if (width <= 0 || height <= 0 || pixels.size < width * height) return null
        return decodeFromLuminance(RGBLuminanceSource(width, height, pixels))
    }

    fun decodeFromYuv(
        yData: ByteArray,
        rowStride: Int,
        imageWidth: Int,
        imageHeight: Int
    ): String? {
        if (rowStride <= 0 || imageWidth <= 0 || imageHeight <= 0) return null
        if (yData.size < rowStride * (imageHeight - 1) + imageWidth) return null
        val source = PlanarYUVLuminanceSource(
            yData,
            rowStride,
            imageHeight,
            0,
            0,
            imageWidth,
            imageHeight,
            false
        )
        return decodeFromLuminance(source)
    }

    fun decodeFromLuminance(source: LuminanceSource): String? {
        val hints = mapOf(
            DecodeHintType.POSSIBLE_FORMATS to listOf(BarcodeFormat.QR_CODE),
            DecodeHintType.TRY_HARDER to true,
            DecodeHintType.CHARACTER_SET to "UTF-8"
        )
        val reader = MultiFormatReader().apply { setHints(hints) }

        val candidates = listOf(
            BinaryBitmap(HybridBinarizer(source)),
            BinaryBitmap(GlobalHistogramBinarizer(source)),
            BinaryBitmap(HybridBinarizer(source.invert()))
        )

        for (bitmap in candidates) {
            try {
                val res = reader.decodeWithState(bitmap)
                if (!res.text.isNullOrBlank()) return res.text.trim()
            } catch (_: Exception) {
                // Try next binarizer
            } finally {
                reader.reset()
            }
        }
        return null
    }
}
