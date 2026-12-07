package com.oneuiwidget.sync

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import java.util.UUID

object BatteryBluetoothSender {
    // Matches BluetoothPhoneReceiver.ServiceUuid in OneUIWidget
    val SERVICE_UUID: UUID = UUID.fromString("e8e10f95-1a70-4b27-9ccf-020102030405")

    fun readPhoneBattery(context: Context): Pair<Int, Boolean> {
        val status = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = status?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = status?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100
        val plugged = status?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        val pct = if (level >= 0 && scale > 0) (level * 100) / scale else 0
        return pct to (plugged != 0)
    }

    @SuppressLint("MissingPermission")
    fun sendToPairedPc(context: Context, pcBluetoothNameContains: String = ""): Boolean {
        val adapter = BluetoothAdapter.getDefaultAdapter() ?: return false
        val target: BluetoothDevice = adapter.bondedDevices.firstOrNull { device ->
            pcBluetoothNameContains.isBlank() ||
                (device.name?.contains(pcBluetoothNameContains, ignoreCase = true) == true)
        } ?: return false

        val (pct, charging) = readPhoneBattery(context)
        val payload = """{"battery":$pct,"charging":$charging}""".toByteArray(Charsets.UTF_8)

        return try {
            val socket = target.createRfcommSocketToServiceRecord(SERVICE_UUID)
            adapter.cancelDiscovery()
            socket.connect()
            socket.outputStream.use { out ->
                out.write(payload)
                out.flush()
            }
            socket.close()
            true
        } catch (_: Exception) {
            false
        }
    }
}
