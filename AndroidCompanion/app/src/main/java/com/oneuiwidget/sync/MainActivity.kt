package com.oneuiwidget.sync

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.bluetooth.BluetoothDevice
import android.content.Intent
import android.content.pm.PackageManager
import android.graphics.Color
import android.graphics.Typeface
import android.graphics.drawable.GradientDrawable
import android.net.Uri
import android.os.Build
import android.os.Bundle
import android.provider.Settings
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.widget.AdapterView
import android.widget.ArrayAdapter
import android.widget.Button
import android.widget.LinearLayout
import android.widget.ScrollView
import android.widget.Spinner
import android.widget.Switch
import android.widget.TextView
import kotlin.concurrent.thread

class MainActivity : Activity() {
    private lateinit var batteryHeroText: TextView
    private lateinit var batterySubText: TextView
    private lateinit var statusText: TextView
    private lateinit var deviceSpinner: Spinner
    private lateinit var permBtn: Button
    private lateinit var autoSyncSwitch: Switch
    private var devices: List<BluetoothDevice> = emptyList()

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        window.statusBarColor = Color.parseColor("#0B0B0E")
        window.navigationBarColor = Color.parseColor("#0B0B0E")

        val scroll = ScrollView(this).apply {
            setBackgroundColor(Color.parseColor("#0B0B0E"))
            isFillViewport = true
        }

        val root = LinearLayout(this).apply {
            orientation = LinearLayout.VERTICAL
            fitsSystemWindows = true
            setPadding(44, 96, 44, 48)
        }

        val appTitle = TextView(this).apply {
            text = "UI Battery Sync"
            textSize = 24f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor("#F5FFFFFF"))
            setPadding(8, 0, 8, 28)
        }

        // Hero Battery Card
        val heroCard = makeCard("#1A191E", 28f).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(40, 36, 40, 36)
        }
        val heroLabel = TextView(this).apply {
            text = "ЗАРЯД ТЕЛЕФОНА"
            textSize = 11f
            letterSpacing = 0.08f
            setTextColor(Color.parseColor("#88FFFFFF"))
        }
        batteryHeroText = TextView(this).apply {
            text = "--%"
            textSize = 48f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor("#00D866"))
            setPadding(0, 4, 0, 2)
        }
        batterySubText = TextView(this).apply {
            text = "Готово к синхронизации"
            textSize = 13f
            setTextColor(Color.parseColor("#AAFFFFFF"))
        }
        heroCard.addView(heroLabel)
        heroCard.addView(batteryHeroText)
        heroCard.addView(batterySubText)

        // Device Selector Card
        val deviceCard = makeCard("#1A191E", 24f).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(36, 28, 36, 24)
        }
        val deviceHeader = LinearLayout(this).apply {
            orientation = LinearLayout.HORIZONTAL
            gravity = Gravity.CENTER_VERTICAL
        }
        val deviceTitle = TextView(this).apply {
            text = "Целевой ноутбук / ПК"
            textSize = 14f
            typeface = Typeface.DEFAULT_BOLD
            setTextColor(Color.parseColor("#E8FFFFFF"))
            layoutParams = LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f)
        }
        val refreshListBtn = TextView(this).apply {
            text = "Обновить"
            textSize = 13f
            setTextColor(Color.parseColor("#00D866"))
            setPadding(16, 8, 8, 8)
            setOnClickListener { loadPairedDevices() }
        }
        deviceHeader.addView(deviceTitle)
        deviceHeader.addView(refreshListBtn)

        deviceSpinner = Spinner(this).apply {
            setPadding(0, 12, 0, 8)
        }
        val hintText = TextView(this).apply {
            text = "Достаточно сопряжения в Bluetooth (нажимать «Подключить» в настройках телефона не нужно)."
            textSize = 11.5f
            setTextColor(Color.parseColor("#77FFFFFF"))
            setPadding(0, 6, 0, 0)
        }
        deviceCard.addView(deviceHeader)
        deviceCard.addView(deviceSpinner)
        deviceCard.addView(hintText)

        permBtn = makePillButton("Разрешить Bluetooth", "#2D2C34", "#FFFFFFFF").apply {
            setOnClickListener { openPermissionOrSettings() }
        }

        val sendBtn = makePillButton("Отправить заряд сейчас", "#00D866", "#0A140E").apply {
            setOnClickListener { syncNow() }
        }

        // Auto-sync Card
        val autoCard = makeCard("#1A191E", 24f).apply {
            orientation = LinearLayout.VERTICAL
            setPadding(36, 26, 36, 26)
        }
        val prefs = getSharedPreferences("oneui_sync_prefs", MODE_PRIVATE)
        val autoEnabled = prefs.getBoolean("auto_sync_enabled", false)
        autoSyncSwitch = Switch(this).apply {
            text = "Автоотправка (раз в 2 мин)"
            textSize = 15f
            setTextColor(Color.parseColor("#F0FFFFFF"))
            isChecked = autoEnabled
            setOnCheckedChangeListener { _, isChecked ->
                prefs.edit().putBoolean("auto_sync_enabled", isChecked).apply()
                toggleAutoSyncService(isChecked)
            }
        }
        val autoHint = TextView(this).apply {
            text = "Экономный режим: уходит в паузу на 5 мин, если ПК спит."
            textSize = 11.5f
            setTextColor(Color.parseColor("#77FFFFFF"))
            setPadding(0, 6, 0, 0)
        }
        autoCard.addView(autoSyncSwitch)
        autoCard.addView(autoHint)

        // Status Card
        val statusCard = makeCard("#141317", 18f).apply {
            setPadding(32, 22, 32, 22)
        }
        statusText = TextView(this).apply {
            text = "Нажмите кнопку выше для проверки связи"
            textSize = 13f
            setTextColor(Color.parseColor("#CCFFFFFF"))
        }
        statusCard.addView(statusText)

        root.addView(appTitle)
        root.addView(heroCard, marginParams(20))
        root.addView(deviceCard, marginParams(20))
        root.addView(permBtn, marginParams(16))
        root.addView(sendBtn, marginParams(20))
        root.addView(autoCard, marginParams(20))
        root.addView(statusCard, marginParams(0))

        scroll.addView(root)
        setContentView(scroll)

        refreshLocalBatteryHeader()
        requestBluetoothPermissionIfNeeded()
        loadPairedDevices()
        if (autoEnabled && hasBluetoothPermission()) {
            toggleAutoSyncService(true)
        }
    }

    private fun makeCard(bgHex: String, radiusDp: Float): LinearLayout {
        val density = resources.displayMetrics.density
        return LinearLayout(this).apply {
            background = GradientDrawable().apply {
                setColor(Color.parseColor(bgHex))
                cornerRadius = radiusDp * density
                setStroke((1 * density).toInt(), Color.parseColor("#1FFFFFFF"))
            }
        }
    }

    private fun makePillButton(label: String, bgHex: String, fgHex: String): Button {
        val density = resources.displayMetrics.density
        return Button(this).apply {
            text = label
            textSize = 15f
            typeface = Typeface.DEFAULT_BOLD
            isAllCaps = false
            setTextColor(Color.parseColor(fgHex))
            setPadding(24, 28, 24, 28)
            background = GradientDrawable().apply {
                setColor(Color.parseColor(bgHex))
                cornerRadius = 24f * density
            }
        }
    }

    private fun marginParams(bottomDp: Int): LinearLayout.LayoutParams {
        val density = resources.displayMetrics.density
        return LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT,
            ViewGroup.LayoutParams.WRAP_CONTENT
        ).apply {
            bottomMargin = (bottomDp * density).toInt()
        }
    }

    private fun refreshLocalBatteryHeader() {
        val (pct, charging) = BatteryBluetoothSender.readPhoneBattery(this)
        batteryHeroText.text = "$pct%"
        batteryHeroText.setTextColor(
            Color.parseColor(
                when {
                    charging -> "#00E676"
                    pct <= 15 -> "#FF5252"
                    pct <= 30 -> "#FFB300"
                    else -> "#00D866"
                }
            )
        )
        batterySubText.text = if (charging) "Заряжается сейчас" else "Работа от аккумулятора"
    }

    override fun onResume() {
        super.onResume()
        refreshLocalBatteryHeader()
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
            requestBluetoothPermissionIfNeeded()
            val intent = Intent(Settings.ACTION_APPLICATION_DETAILS_SETTINGS).apply {
                data = Uri.fromParts("package", packageName, null)
            }
            startActivity(intent)
        }
    }

    @SuppressLint("MissingPermission")
    private fun loadPairedDevices() {
        if (!hasBluetoothPermission()) {
            permBtn.visibility = View.VISIBLE
            statusText.text = "Разрешите «Устройства поблизости» для доступа к Bluetooth"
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
            override fun getView(position: Int, convertView: View?, parent: ViewGroup): View {
                val v = super.getView(position, convertView, parent) as TextView
                v.setTextColor(Color.WHITE)
                v.textSize = 15f
                return v
            }

            override fun getDropDownView(position: Int, convertView: View?, parent: ViewGroup): View {
                val v = super.getDropDownView(position, convertView, parent) as TextView
                v.setTextColor(Color.WHITE)
                v.setBackgroundColor(Color.parseColor("#222026"))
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

    private fun syncNow() {
        if (!hasBluetoothPermission()) {
            requestBluetoothPermissionIfNeeded()
            return
        }
        refreshLocalBatteryHeader()
        statusText.text = "Подключение к ПК..."
        thread {
            val (_, msg) = BatteryBluetoothSender.sendToPairedPc(this)
            runOnUiThread {
                statusText.text = msg
            }
        }
    }
}
