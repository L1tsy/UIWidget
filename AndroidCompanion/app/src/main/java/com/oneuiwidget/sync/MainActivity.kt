package com.oneuiwidget.sync

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.bluetooth.BluetoothDevice
import android.content.Intent
import android.content.pm.PackageManager
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.View
import android.widget.AdapterView
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.LinearLayout
import android.widget.Spinner
import android.widget.Switch
import android.widget.TextView
import kotlin.concurrent.thread

class MainActivity : Activity() {
    private lateinit var statusText: TextView
    private lateinit var deviceSpinner: Spinner
    private lateinit var permBtn: Button
    private lateinit var autoSyncSwitch: Switch
    private var devices: List<BluetoothDevice> = emptyList()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        val layout = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            fitsSystemWindows = true
            setPadding(48, 120, 48, 48)
        }

        val title = TextView(this).apply {
            text = "Выберите ноутбук / ПК:"
            textSize = 16f
        }

        deviceSpinner = Spinner(this).apply {
            setPadding(0, 16, 0, 24)
        }

        val hintText = TextView(this).apply {
            text = "Достаточно сопряжения в Bluetooth (нажимать «Подключить» в настройках телефона не нужно)."
            textSize = 12f
            alpha = 0.7f
            setPadding(0, 0, 0, 20)
        }

        permBtn = Button(this).apply {
            text = "Разрешить Bluetooth (Устройства поблизости)"
            setOnClickListener { openPermissionOrSettings() }
        }

        statusText = TextView(this).apply {
            text = "Готово к отправке заряда"
            textSize = 15f
            setPadding(0, 20, 0, 24)
        }

        val sendBtn = Button(this).apply {
            text = "Отправить заряд по Bluetooth"
            setOnClickListener { syncNow() }
        }

        val refreshListBtn = Button(this).apply {
            text = "Обновить список устройств"
            setOnClickListener { loadPairedDevices() }
        }

        val prefs = getSharedPreferences("oneui_sync_prefs", MODE_PRIVATE)
        val autoEnabled = prefs.getBoolean("auto_sync_enabled", false)
        autoSyncSwitch = Switch(this).apply {
            text = "Автоотправка (каждые 2 мин)"
            textSize = 15f
            setTextColor(android.graphics.Color.WHITE)
            setPadding(0, 24, 0, 24)
            isChecked = autoEnabled
            setOnCheckedChangeListener { _, isChecked ->
                prefs.edit().putBoolean("auto_sync_enabled", isChecked).apply()
                toggleAutoSyncService(isChecked)
            }
        }

        layout.addView(title)
        layout.addView(deviceSpinner)
        layout.addView(hintText)
        layout.addView(permBtn)
        layout.addView(sendBtn)
        layout.addView(refreshListBtn)
        layout.addView(autoSyncSwitch)
        layout.addView(statusText)
        setContentView(layout)

        requestBluetoothPermissionIfNeeded()
        loadPairedDevices()
        if (autoEnabled && hasBluetoothPermission()) {
            toggleAutoSyncService(true)
        }
    }

    private fun toggleAutoSyncService(enable: Boolean) {
        if (enable && !hasBluetoothPermission()) {
            autoSyncSwitch.isChecked = false
            requestBluetoothPermissionIfNeeded()
            return
        }
        val intent = Intent(this, BatterySyncService::class.java)
        if (enable) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                startForegroundService(intent)
            } else {
                startService(intent)
            }
            statusText.text = "Автосинхронизация включена (раз в 2 мин)"
        } else {
            stopService(intent)
            statusText.text = "Автосинхронизация выключена"
        }
    }

    override fun onResume() {
        super.onResume()
        loadPairedDevices()
    }

    override fun onRequestPermissionsResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        loadPairedDevices()
    }

    private fun hasBluetoothPermission(): Boolean {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.S) return true
        return checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) == PackageManager.PERMISSION_GRANTED
    }

    private fun requestBluetoothPermissionIfNeeded() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && !hasBluetoothPermission()) {
            requestPermissions(
                arrayOf(Manifest.permission.BLUETOOTH_CONNECT, Manifest.permission.BLUETOOTH_SCAN),
                100
            )
        }
    }

    private fun openPermissionOrSettings() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && !hasBluetoothPermission()) {
            if (shouldShowRequestPermissionRationale(Manifest.permission.BLUETOOTH_CONNECT)) {
                requestBluetoothPermissionIfNeeded()
            } else {
                requestBluetoothPermissionIfNeeded()
                val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                    data = Uri.fromParts("package", packageName, null)
                }
                startActivity(intent)
            }
        }
    }

    @SuppressLint("MissingPermission")
    private fun loadPairedDevices() {
        if (!hasBluetoothPermission()) {
            permBtn.visibility = View.VISIBLE
            statusText.text = "Нажмите кнопку выше и разрешите «Устройства поблизости»"
            return
        }

        permBtn.visibility = View.GONE
        devices = BatteryBluetoothSender.getPairedDevicesSorted(this)
        val labels = if (devices.isEmpty()) {
            listOf("Нет сопряжённых устройств")
        } else {
            devices.map { "${it.name ?: "Без имени"} (${it.address})" }
        }

        val adapter = object : ArrayAdapter<String>(this, android.R.layout.simple_spinner_item, labels) {
            override fun getView(position: Int, convertView: View?, parent: android.view.ViewGroup): View {
                val v = super.getView(position, convertView, parent) as TextView
                v.setTextColor(android.graphics.Color.WHITE)
                v.textSize = 15f
                return v
            }

            override fun getDropDownView(position: Int, convertView: View?, parent: android.view.ViewGroup): View {
                val v = super.getDropDownView(position, convertView, parent) as TextView
                v.setTextColor(android.graphics.Color.WHITE)
                v.setBackgroundColor(android.graphics.Color.parseColor("#222024"))
                v.setPadding(32, 24, 32, 24)
                return v
            }
        }
        deviceSpinner.adapter = adapter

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
        if (!hasBluetoothPermission()) {
            requestBluetoothPermissionIfNeeded()
            return
        }
        statusText.text = "Подключение..."
        thread {
            val (_, msg) = BatteryBluetoothSender.sendToPairedPc(this)
            runOnUiThread {
                statusText.text = msg
            }
        }
    }
}
