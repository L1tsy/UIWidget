package com.oneuiwidget.sync

import android.annotation.SuppressLint
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothDevice
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import kotlin.concurrent.thread

/**
 * Listens for Bluetooth connection or battery changes and pushes the phone's
 * battery over Bluetooth RFCOMM only when Bluetooth is enabled and the PC is reachable.
 */
class BatterySyncReceiver : BroadcastReceiver() {
    @SuppressLint("MissingPermission")
    override fun onReceive(context: Context, intent: Intent) {
        val adapter = BluetoothAdapter.getDefaultAdapter() ?: return
        if (!adapter.isEnabled) return

        val action = intent.action ?: return
        if (action != BluetoothDevice.ACTION_ACL_CONNECTED && action != Intent.ACTION_BATTERY_CHANGED) {
            return
        }

        val pendingResult = goAsync()
        thread {
            try {
                BatteryBluetoothSender.sendToPairedPc(context)
            } finally {
                pendingResult.finish()
            }
        }
    }
}
