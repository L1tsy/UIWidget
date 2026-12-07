package com.oneuiwidget.sync

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.bluetooth.BluetoothDevice
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.view.View
import android.widget.AdapterView
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.LinearLayout
import android.widget.Spinner
import android.widget.TextView
import kotlin.concurrent.thread

class MainActivity : Activity() {
    private lateinit var statusText: TextView
    private lateinit var deviceSpinner: Spinner
    private var devices: List<BluetoothDevice> = emptyList()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val layout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(48, 64, 48, 48)
        }

        val title = TextView(this).apply {
            text = "Выберите ноутбук / ПК:"
            textSize = 15f
        }

        deviceSpinner = Spinner(this).apply {
            setPadding(0, 16, 0, 24)
        }

        statusText = TextView(this).apply {
            text = "Готово к отправке заряда"
            textSize = 15f
            setPadding(0, 16, 0, 24)
        }

        val sendBtn = Button(this).apply {
            text = "Отправить заряд по Bluetooth"
            setOnClickListener { syncNow() }
        }

        val refreshListBtn = Button(this).apply {
            text = "Обновить список устройств"
            setOnClickListener { loadPairedDevices() }
        }

        layout.addView(title)
        layout.addView(deviceSpinner)
        layout.addView(sendBtn)
        layout.addView(refreshListBtn)
        layout.addView(statusText)
        setContentView(layout)

        requestBluetoothPermissionIfNeeded()
        loadPairedDevices()
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        loadPairedDevices()
    }

    private fun requestBluetoothPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) {
            if (checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(arrayOf(Manifest.permission.BLUETOOTH_CONNECT), 100)
            }
        }
    }

    @SuppressLint("MissingPermission")
    private fun loadPairedDevices() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S &&
            checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED
        ) {
            statusText.text = "Нужно разрешение на Bluetooth"
            return
        }

        devices = BatteryBluetoothSender.getPairedDevicesSorted(this)
        val labels = if (devices.isEmpty()) {
            listOf("Нет сопряжённых устройств")
        } else {
            devices.map { "${it.name ?: "Без имени"} (${it.address})" }
        }

        deviceSpinner.adapter = ArrayAdapter(this, android.R.layout.simple_spinner_dropdown_item, labels)

        val savedAddr = BatteryBluetoothSender.getSelectedDeviceAddress(this)
        val idx = devices.indexOfFirst { it.address == savedAddr }
        if (idx >= 0) {
            deviceSpinner.setSelection(idx)
        } else if (devices.isNotEmpty()) {
            BatteryBluetoothSender.saveSelectedDeviceAddress(this, devices[0].address)
        }

        deviceSpinner.onItemSelectedListener = object : AdapterView.OnItemSelectedListener {
            override fun onItemSelected(parent: AdapterView<*>?, view: View?, position: Int, id: Long) {
                if (position in devices.indices) {
                    BatteryBluetoothSender.saveSelectedDeviceAddress(this@MainActivity, devices[position].address)
                }
            }

            override fun onNothingSelected(parent: AdapterView<*>?) {}
        }
    }

    private fun syncNow() {
        statusText.text = "Подключение..."
        thread {
            val (_, msg) = BatteryBluetoothSender.sendToPairedPc(this)
            runOnUiThread {
                statusText.text = msg
            }
        }
    }
}
