package com.oneuiwidget.sync

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothClass
import android.bluetooth.BluetoothDevice
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.os.BatteryManager
import java.util.UUID

object BatteryBluetoothSender {
    val SERVICE_UUID: UUID = UUID.fromString("e8e10f95-1a70-4b27-9ccf-020102030405")
    private const val PREFS_NAME = "oneui_sync_prefs"
    private const val KEY_DEVICE_ADDR = "selected_pc_addr"

    fun readPhoneBattery(context: Context): Pair<Int, Boolean> {
        val status = context.registerReceiver(null, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        val level = status?.getIntExtra(BatteryManager.EXTRA_LEVEL, -1) ?: -1
        val scale = status?.getIntExtra(BatteryManager.EXTRA_SCALE, 100) ?: 100
        val plugged = status?.getIntExtra(BatteryManager.EXTRA_PLUGGED, 0) ?: 0
        val pct = if (level >= 0 && scale > 0) (level * 100) / scale else 0
        return pct to (plugged != 0)
    }

    fun saveSelectedDeviceAddress(context: Context, address: String) {
        context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            .edit()
            .putString(KEY_DEVICE_ADDR, address)
            .apply()
    }

    fun getSelectedDeviceAddress(context: Context): String? {
        return context.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)
            .getString(KEY_DEVICE_ADDR, null)
    }

    @SuppressLint("MissingPermission")
    fun getPairedDevicesSorted(context: Context): List<BluetoothDevice> {
        val adapter = BluetoothAdapter.getDefaultAdapter() ?: return emptyList()
        if (!adapter.isEnabled) return emptyList()
        return adapter.bondedDevices
            .sortedByDescending { it.bluetoothClass?.majorDeviceClass == BluetoothClass.Device.Major.COMPUTER }
    }

    @SuppressLint("MissingPermission")
    fun sendToPairedPc(context: Context): Pair<Boolean, String> {
        val adapter = BluetoothAdapter.getDefaultAdapter()
            ?: return false to "Bluetooth не найден"
        if (!adapter.isEnabled)
            return false to "Bluetooth выключен"

        val savedAddr = getSelectedDeviceAddress(context)
        val devices = getPairedDevicesSorted(context)
        val target: BluetoothDevice = devices.firstOrNull { it.address == savedAddr }
            ?: devices.firstOrNull { it.bluetoothClass?.majorDeviceClass == BluetoothClass.Device.Major.COMPUTER }
            ?: devices.firstOrNull()
            ?: return false to "Нет сопряжённых устройств Bluetooth"

        val (pct, charging) = readPhoneBattery(context)
        val payload = """{"battery":$pct,"charging":$charging}""".toByteArray(Charsets.UTF_8)

        adapter.cancelDiscovery()

        var lastError = ""
        for (insecure in listOf(false, true)) {
            try {
                val socket = if (insecure) {
                    target.createInsecureRfcommSocketToServiceRecord(SERVICE_UUID)
                } else {
                    target.createRfcommSocketToServiceRecord(SERVICE_UUID)
                }
                socket.connect()
                socket.outputStream.write(payload)
                socket.outputStream.flush()

                // Wait briefly for Windows "OK" ACK to guarantee delivery before closing.
                val ackBuf = ByteArray(16)
                val read = try {
                    socket.inputStream.read(ackBuf)
                } catch (_: Exception) { 0 }
                socket.close()

                val ack = if (read > 0) String(ackBuf, 0, read, Charsets.UTF_8).trim() else ""
                val time = java.text.SimpleDateFormat("HH:mm:ss", java.util.Locale.getDefault()).format(java.util.Date())
                val prefix = if (ack.startsWith("OK")) "Подтверждено ПК" else "Отправлено"
                return true to "$time · $prefix: $pct% (${target.name ?: target.address})"
            } catch (e: Exception) {
                lastError = e.message ?: e.javaClass.simpleName
            }
        }

        return false to "Не удалось подключиться к ${target.name ?: target.address}: $lastError"
    }
}
