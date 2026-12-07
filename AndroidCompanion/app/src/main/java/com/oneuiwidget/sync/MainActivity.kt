package com.oneuiwidget.sync

import android.Manifest
import android.app.Activity
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.widget.Button
import android.widget.LinearLayout
import android.widget.TextView
import kotlin.concurrent.thread

class MainActivity : Activity() {
    private lateinit var statusText: TextView

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val layout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(48, 64, 48, 48)
        }

        statusText = TextView(this).apply {
            text = "Готово к отправке заряда на ноутбук"
            textSize = 16f
        }

        val sendBtn = Button(this).apply {
            text = "Отправить заряд по Bluetooth"
            setOnClickListener { syncNow() }
        }

        layout.addView(statusText)
        layout.addView(sendBtn)
        setContentView(layout)

        requestBluetoothPermissionIfNeeded()
    }

    private fun requestBluetoothPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            if (checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(arrayOf(Manifest.permission.BLUETOOTH_CONNECT), 100)
            }
        }
    }

    private fun syncNow() {
        statusText.text = "Отправка..."
        thread {
            val (pct, charging) = BatteryBluetoothSender.readPhoneBattery(this)
            val ok = BatteryBluetoothSender.sendToPairedPc(this)
            runOnUiThread {
                statusText.text = if (ok) {
                    "Отправлено: $pct%${if (charging) " (зарядка)" else ""}"
                } else {
                    "Не удалось подключиться. Проверьте Bluetooth и запуск OneUIWidget на ноуте."
                }
            }
        }
    }
}
