package com.oneuiwidget.sync

import android.annotation.SuppressLint
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.app.Service
import android.bluetooth.BluetoothAdapter
import android.bluetooth.BluetoothServerSocket
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.ServiceInfo
import android.os.Build
import android.os.Handler
import android.os.IBinder
import android.os.Looper
import java.util.UUID
import kotlin.concurrent.thread

/**
 * Battery-friendly background sync service:
 * - Sends battery every ~2 minutes (or immediately when %/charging changes, with 60s cooldown).
 * - Backs off to 5 minutes if the laptop is offline/unreachable so it doesn't drain phone battery.
 * - Passively listens for laptop's "Refresh" button pull requests over Bluetooth RFCOMM.
 */
class BatterySyncService : Service() {
    companion object {
        val PULL_UUID: UUID = UUID.fromString("e8e10f95-1a70-4b27-9ccf-020102030406")
        private const val CHANNEL_ID = "oneui_battery_sync_channel"
        private const val NOTIF_ID = 1001

        private const val NORMAL_INTERVAL_MS = 120_000L // 2 minutes
        private const val BACKOFF_INTERVAL_MS = 300_000L // 5 minutes when laptop unreachable
        private const val CHANGE_COOLDOWN_MS = 60_000L   // at most once per minute on % change
    }

    private val handler = Handler(Looper.getMainLooper())
    @Volatile private var running = false
    private var serverSocket: BluetoothServerSocket? = null

    private var lastSentPercent = -1
    private var lastSentCharging = false
    private var lastAttemptMs = 0L
    private var currentIntervalMs = NORMAL_INTERVAL_MS

    private val batteryReceiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            val (pct, charging) = BatteryBluetoothSender.readPhoneBattery(context)
            val now = System.currentTimeMillis()
            if ((pct != lastSentPercent || charging != lastSentCharging) &&
                (now - lastAttemptMs >= CHANGE_COOLDOWN_MS)
            ) {
                triggerSyncAsync()
            }
        }
    }

    private val periodicRunnable = object : Runnable {
        override fun run() {
            if (!running) return
            triggerSyncAsync()
            handler.postDelayed(this, currentIntervalMs)
        }
    }

    override fun onCreate() {
        super.onCreate()
        running = true
        createNotificationChannel()
        val notif = buildNotification()
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            startForeground(NOTIF_ID, notif, ServiceInfo.FOREGROUND_SERVICE_TYPE_CONNECTED_DEVICE)
        } else {
            startForeground(NOTIF_ID, notif)
        }

        registerReceiver(batteryReceiver, IntentFilter(Intent.ACTION_BATTERY_CHANGED))
        handler.post(periodicRunnable)
        startPassivePullListener()
    }

    override fun onStartCommand(intent: Intent?, flags: Int, startId: Int): Int {
        return START_STICKY
    }

    override fun onDestroy() {
        running = false
        handler.removeCallbacks(periodicRunnable)
        try { unregisterReceiver(batteryReceiver) } catch (_: Exception) {}
        try { serverSocket?.close() } catch (_: Exception) {}
        super.onDestroy()
    }

    override fun onBind(intent: Intent?): IBinder? = null

    private fun triggerSyncAsync() {
        val now = System.currentTimeMillis()
        if (now - lastAttemptMs < 15_000L) return
        lastAttemptMs = now

        thread {
            val (pct, charging) = BatteryBluetoothSender.readPhoneBattery(this)
            val (ok, _) = BatteryBluetoothSender.sendToPairedPc(this)
            if (ok) {
                lastSentPercent = pct
                lastSentCharging = charging
                currentIntervalMs = NORMAL_INTERVAL_MS
            } else {
                // Laptop is asleep/out of range: back off to save phone battery.
                currentIntervalMs = BACKOFF_INTERVAL_MS
            }
        }
    }

    @SuppressLint("MissingPermission")
    private fun startPassivePullListener() {
        thread {
            while (running) {
                try {
                    val adapter = BluetoothAdapter.getDefaultAdapter() ?: break
                    if (!adapter.isEnabled) {
                        Thread.sleep(10_000)
                        continue
                    }

                    serverSocket = adapter.listenUsingRfcommWithServiceRecord("OneUIBatteryPull", PULL_UUID)
                    while (running) {
                        val socket = serverSocket?.accept() ?: break
                        try {
                            val (pct, charging) = BatteryBluetoothSender.readPhoneBattery(this)
                            val payload = """{"battery":$pct,"charging":$charging}""".toByteArray(Charsets.UTF_8)
                            socket.outputStream.write(payload)
                            socket.outputStream.flush()
                            lastSentPercent = pct
                            lastSentCharging = charging
                        } catch (_: Exception) {
                        } finally {
                            try { socket.close() } catch (_: Exception) {}
                        }
                    }
                } catch (_: Exception) {
                    try { serverSocket?.close() } catch (_: Exception) {}
                    if (running) {
                        try { Thread.sleep(10_000) } catch (_: Exception) {}
                    }
                }
            }
        }
    }

    private fun createNotificationChannel() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            val channel = NotificationChannel(
                CHANNEL_ID,
                "Фоновая синхронизация батареи",
                NotificationManager.IMPORTANCE_MIN
            ).apply {
                setShowBadge(false)
            }
            getSystemService(NotificationManager::class.java)?.createNotificationChannel(channel)
        }
    }

    private fun buildNotification(): Notification {
        val openIntent = Intent(this, MainActivity::class.java)
        val pi = PendingIntent.getActivity(
            this, 0, openIntent,
            PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT
        )
        val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
            Notification.Builder(this, CHANNEL_ID)
        } else {
            @Suppress("DEPRECATION")
            Notification.Builder(this)
        }
        return builder
            .setContentTitle("OneUI Battery Sync")
            .setContentText("Синхронизация заряда с ПК (раз в 2 мин)")
            .setSmallIcon(R.mipmap.ic_launcher)
            .setContentIntent(pi)
            .setOngoing(true)
            .build()
    }
}
