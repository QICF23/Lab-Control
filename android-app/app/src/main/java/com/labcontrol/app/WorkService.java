package com.labcontrol.app;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.os.Build;
import android.os.IBinder;

// Keeps the process alive while a wake/unlock job is running in the
// background (e.g. screen off, app not in front), so Android does not
// kill the network operation mid-flight. Shown only while work is active;
// MainActivity stops it as soon as no PC has a running job.
//
// Declared as a dataSync foreground service: the work is a short
// user-initiated network operation (sending wake/unlock commands to PCs
// on the local network and waiting for their replies).
public class WorkService extends Service {
    static final java.util.concurrent.atomic.AtomicInteger uiWork =
            new java.util.concurrent.atomic.AtomicInteger(0);
    static final java.util.concurrent.atomic.AtomicInteger schedWork =
            new java.util.concurrent.atomic.AtomicInteger(0);
    static volatile boolean scheduleCancelled = false;
    static boolean anyWork() { return uiWork.get() > 0 || schedWork.get() > 0; }
    static final String CHANNEL_ID = "labcontrol_work";
    static final int NOTIF_ID = 1001;

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        String text = (intent != null) ? intent.getStringExtra("text") : null;
        if (text == null || text.isEmpty()) text = I18n.t(this, "পিসিতে কাজ চলছে...", "Working on the PCs...");

        NotificationManager nm = (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
        // Creating the channel again also refreshes its name, so it
        // follows the app language chosen in the menu.
        if (nm != null) {
            NotificationChannel channel = new NotificationChannel(
                    CHANNEL_ID, I18n.t(this, "Lab Control কাজ", "Lab Control work"), NotificationManager.IMPORTANCE_LOW);
            channel.setShowBadge(false);
            nm.createNotificationChannel(channel);
        }

        Notification n = new Notification.Builder(this, CHANNEL_ID)
                .setContentTitle("Lab Control")
                .setContentText(text)
                .setSmallIcon(android.R.drawable.stat_notify_sync)
                .setOngoing(true)
                .build();

        if (Build.VERSION.SDK_INT >= 29) {
            startForeground(NOTIF_ID, n, ServiceInfo.FOREGROUND_SERVICE_TYPE_DATA_SYNC);
        } else {
            startForeground(NOTIF_ID, n);
        }
        final String sched = (intent != null) ? intent.getStringExtra("sched_action") : null;
        if (sched != null) {
            scheduleCancelled = false;
            schedWork.incrementAndGet();
            final android.content.Context ctx = getApplicationContext();
            final int sid = startId;
            new Thread(new Runnable() {
                public void run() {
                    try { ScheduleReceiver.runSchedule(ctx, sched); }
                    finally {
                        schedWork.decrementAndGet();
                        if (!anyWork()) stopSelf(sid);
                    }
                }
            }).start();
        }
        return START_NOT_STICKY;
    }

    // Android 15+ caps dataSync foreground services; if the cap is hit,
    // stop cleanly instead of being killed with an exception.
    @Override
    public void onTimeout(int startId, int fgsType) {
        scheduleCancelled = true;
        stopSelf(startId);
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
