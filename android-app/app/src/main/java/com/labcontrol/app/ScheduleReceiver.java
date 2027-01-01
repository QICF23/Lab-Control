package com.labcontrol.app;

import android.app.AlarmManager;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.net.DhcpInfo;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.URL;
import java.nio.charset.Charset;
import java.security.KeyStore;
import java.util.ArrayList;
import java.util.Calendar;
import java.util.List;

import javax.crypto.Cipher;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

// Daily schedule: at the set times, power on + unlock all PCs of the active
// profile on the current Wi-Fi, or shut them down. Runs even when the app
// UI is closed; re-arms itself for the next day and after reboot.
public class ScheduleReceiver extends BroadcastReceiver {
    static final int PORT = 8765;
    static final Object LOG_LOCK = new Object();
    static final String ACTION_SCHEDULE = "com.labcontrol.app.SCHEDULE";

    @Override
    public void onReceive(Context context, Intent intent) {
        String ia = intent != null ? intent.getAction() : null;
        boolean boot = Intent.ACTION_BOOT_COMPLETED.equals(ia);
        if (!boot && !ACTION_SCHEDULE.equals(ia)) return;
        String action = boot ? null : intent.getStringExtra("sched_action");
        arm(context);
        if (action == null) return; // boot: only re-arm
        final Context ctx = context.getApplicationContext();
        // Hand the work to the foreground service: a broadcast receiver is
        // killed after ~10 seconds, far too short for wake + unlock.
        Intent svc = new Intent(ctx, WorkService.class);
        svc.putExtra("sched_action", action);
        svc.putExtra("text", action.equals("on") ? I18n.t(ctx, "সময়সূচি: পিসি চালু ও আনলক হচ্ছে...", "Schedule: turning on & unlocking PCs...")
                : I18n.t(ctx, "সময়সূচি: পিসি বন্ধ হচ্ছে...", "Schedule: shutting down PCs..."));
        try {
            ctx.startForegroundService(svc);
        } catch (Exception refused) {
            // Android refuses a background foreground-service start when the
            // alarm was inexact (exact-alarm permission not granted). Run the
            // schedule on a worker thread instead, holding a wake lock, so the
            // scheduled action still happens.
            final PendingResult pr = goAsync();
            runScheduleFallback(ctx, action, pr);
        }
    }

    static void runScheduleFallback(final Context ctx, final String action,
            final PendingResult pr) {
        final android.os.PowerManager.WakeLock wl = ((android.os.PowerManager)
                ctx.getSystemService(Context.POWER_SERVICE))
                .newWakeLock(android.os.PowerManager.PARTIAL_WAKE_LOCK, "labcontrol:schedule");
        wl.acquire(10 * 60 * 1000L);
        new Thread(new Runnable() {
            public void run() {
                try {
                    runSchedule(ctx, action);
                } finally {
                    if (wl.isHeld()) wl.release();
                    if (pr != null) pr.finish();
                }
            }
        }).start();
    }

    static void arm(Context context) {
        SharedPreferences prefs = context.getSharedPreferences("labcontrol", Context.MODE_PRIVATE);
        armOne(context, prefs, "sched_on", "on", 7001);
        armOne(context, prefs, "sched_off", "off", 7002);
    }

    static void armOne(Context context, SharedPreferences prefs, String key, String action, int code) {
        AlarmManager am = (AlarmManager) context.getSystemService(Context.ALARM_SERVICE);
        if (am == null) return;
        Intent i = new Intent(context, ScheduleReceiver.class);
        i.setAction(ACTION_SCHEDULE);
        i.putExtra("sched_action", action);
        PendingIntent pi = PendingIntent.getBroadcast(context, code, i,
                PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE);
        if (!prefs.getBoolean(key + "_enabled", false)) {
            am.cancel(pi);
            return;
        }
        int h = prefs.getInt(key + "_hour", 8);
        int m = prefs.getInt(key + "_min", 0);
        Calendar cal = Calendar.getInstance();
        cal.set(Calendar.HOUR_OF_DAY, h);
        cal.set(Calendar.MINUTE, m);
        cal.set(Calendar.SECOND, 0);
        cal.set(Calendar.MILLISECOND, 0);
        String days = prefs.getString(key + "_days", "1,2,3,4,5,6,7");
        boolean anyDay = false;
        for (String part : days.split(",")) {
            try {
                int d = Integer.parseInt(part.trim());
                if (d >= 1 && d <= 7) anyDay = true;
            } catch (Exception ignored) {}
        }
        if (!anyDay) { am.cancel(pi); return; }
        for (int k = 0; k < 8; k++) {
            boolean dayOn = false;
            for (String part : days.split(","))
                if (part.trim().equals(String.valueOf(cal.get(Calendar.DAY_OF_WEEK)))) dayOn = true;
            if (dayOn && cal.getTimeInMillis() > System.currentTimeMillis()) break;
            cal.add(Calendar.DAY_OF_YEAR, 1);
        }
        if (Build.VERSION.SDK_INT >= 31 && am.canScheduleExactAlarms()) {
            am.setExactAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, cal.getTimeInMillis(), pi);
        } else {
            am.setAndAllowWhileIdle(AlarmManager.RTC_WAKEUP, cal.getTimeInMillis(), pi);
        }
    }

    static class PcInfo {
        String ip, mac, net, name;
    }

    static void runSchedule(Context ctx, String action) {
        SharedPreferences prefs = ctx.getSharedPreferences("labcontrol", Context.MODE_PRIVATE);
        String token = decryptToken(prefs.getString("token_enc", null));
        if (token.isEmpty()) return;
        String key = networkKey(ctx);
        if (key.isEmpty()) return; // not on Wi-Fi: never target every network
        List<PcInfo> pcs = new ArrayList<PcInfo>();
        try {
            JSONArray arr = new JSONArray(prefs.getString("pcs", "[]"));
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.getJSONObject(i);
                PcInfo p = new PcInfo();
                p.ip = o.optString("ip");
                p.mac = o.optString("mac");
                p.net = o.optString("net");
                p.name = o.optString("name", p.ip);
                if (p.net.isEmpty() || key.equals(p.net)) pcs.add(p);
            }
        } catch (Exception ignored) {}
        if (pcs.isEmpty()) return;

        if (action.equals("off")) {
            for (PcInfo p : pcs) {
                boolean ok = post(p.ip, "/shutdown", token, 4000);
                logHistory(prefs, p.name, I18n.t(ctx, "সময়সূচি: বন্ধ", "Schedule: shut down"), ok);
            }
            return;
        }
        // on: wake everything, then unlock as each PC answers (up to ~3 min)
        for (PcInfo p : pcs) wake(ctx, p);
        long deadline = System.currentTimeMillis() + 180000;
        List<PcInfo> pending = new ArrayList<PcInfo>(pcs);
        // PCs whose first unlock attempt failed get exactly one retry on
        // a later pass (the PC may still have been reaching the sign-in
        // screen). Only the final result goes to history, once per PC.
        List<PcInfo> unlockRetried = new ArrayList<PcInfo>();
        while (!pending.isEmpty() && System.currentTimeMillis() < deadline
                && !WorkService.scheduleCancelled) {
            final List<PcInfo> done = java.util.Collections.synchronizedList(new ArrayList<PcInfo>());
            final java.util.concurrent.CountDownLatch latch =
                    new java.util.concurrent.CountDownLatch(pending.size());
            for (final PcInfo p : new ArrayList<PcInfo>(pending)) {
                new Thread(new Runnable() {
                    public void run() {
                        try {
                            if (post(p.ip, "/status", token, 3000)) {
                                boolean ok = post(p.ip, "/unlock", token, 30000);
                                synchronized (unlockRetried) {
                                    if (ok || unlockRetried.contains(p)) {
                                        logHistory(prefs, p.name, I18n.t(ctx, "সময়সূচি: চালু ও আনলক", "Schedule: turn on & unlock"), ok);
                                        done.add(p);
                                    } else {
                                        unlockRetried.add(p);
                                    }
                                }
                            }
                        } finally { latch.countDown(); }
                    }
                }).start();
            }
            try {
                long left = deadline - System.currentTimeMillis();
                latch.await(Math.max(1, left), java.util.concurrent.TimeUnit.MILLISECONDS);
            } catch (InterruptedException ignored) {}
            pending.removeAll(done);
            if (pending.isEmpty()) break;
            try { Thread.sleep(8000); } catch (InterruptedException ignored) {}
            for (PcInfo p : pending) wake(ctx, p);
        }
        for (PcInfo p : pending) logHistory(prefs, p.name, I18n.t(ctx, "সময়সূচি: চালু ও আনলক", "Schedule: turn on & unlock"), false);
    }

    static void logHistory(SharedPreferences prefs, String pc, String action, boolean ok) {
        synchronized (LOG_LOCK) {
        try {
            JSONArray arr = new JSONArray(prefs.getString("log", "[]"));
            JSONObject o = new JSONObject();
            o.put("t", System.currentTimeMillis());
            o.put("pc", pc);
            o.put("a", action);
            o.put("ok", ok);
            o.put("m", "");
            JSONArray out = new JSONArray();
            for (int i = Math.max(0, arr.length() - 99); i < arr.length(); i++) out.put(arr.get(i));
            out.put(o);
            prefs.edit().putString("log", out.toString()).apply();
        } catch (Exception ignored) {}
        }
    }

    static boolean post(String ip, String path, String token, int timeoutMs) {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL("http://" + ip + ":" + PORT + path).openConnection();
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(timeoutMs);
            conn.setReadTimeout(timeoutMs);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json");
            JSONObject body = new JSONObject();
            body.put("token", token);
            byte[] bytes = body.toString().getBytes(Charset.forName("UTF-8"));
            OutputStream os = conn.getOutputStream();
            os.write(bytes);
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
            if (is != null) {
                byte[] buf = new byte[4096];
                while (is.read(buf) > 0) { /* drain */ }
                is.close();
            }
            return code == 200;
        } catch (Exception e) {
            return false;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    static void wake(Context ctx, PcInfo p) {
        if (p.mac == null || p.mac.isEmpty()) return;
        if (p.ip == null || p.ip.lastIndexOf('.') < 0) return;
        WifiManager.MulticastLock lock = null;
        DatagramSocket sock = null;
        try {
            WifiManager wm = (WifiManager) ctx.getApplicationContext()
                    .getSystemService(Context.WIFI_SERVICE);
            if (wm != null) {
                lock = wm.createMulticastLock("labcontrol:wol");
                lock.setReferenceCounted(false);
                lock.acquire();
            }
            String hex = p.mac.replace(":", "").replace("-", "");
            if (hex.length() != 12) return;
            byte[] mac = new byte[6];
            for (int i = 0; i < 6; i++)
                mac[i] = (byte) Integer.parseInt(hex.substring(i * 2, i * 2 + 2), 16);
            byte[] packet = new byte[102];
            for (int i = 0; i < 6; i++) packet[i] = (byte) 0xFF;
            for (int i = 1; i <= 16; i++) System.arraycopy(mac, 0, packet, i * 6, 6);
            String base = p.ip.substring(0, p.ip.lastIndexOf('.') + 1);
            sock = new DatagramSocket();
            sock.setBroadcast(true);
            for (String target : new String[]{base + "255", "255.255.255.255"}) {
                try {
                    sock.send(new DatagramPacket(packet, packet.length,
                            InetAddress.getByName(target), 9));
                } catch (Exception ignored) {}
            }
        } catch (Exception ignored) {
        } finally {
            if (sock != null) sock.close();
            if (lock != null && lock.isHeld()) lock.release();
        }
    }

    static String networkKey(Context ctx) {
        try {
            WifiManager wm = (WifiManager) ctx.getApplicationContext()
                    .getSystemService(Context.WIFI_SERVICE);
            int ip = wm.getConnectionInfo().getIpAddress();
            if (ip == 0) return "";
            String ipStr = (ip & 0xff) + "." + ((ip >> 8) & 0xff) + "."
                    + ((ip >> 16) & 0xff) + "." + ((ip >> 24) & 0xff);
            String base = ipStr.substring(0, ipStr.lastIndexOf('.') + 1);
            String gw = "";
            DhcpInfo dhcp = wm.getDhcpInfo();
            if (dhcp != null && dhcp.gateway != 0) {
                int g = dhcp.gateway;
                gw = (g & 0xff) + "." + ((g >> 8) & 0xff) + "."
                        + ((g >> 16) & 0xff) + "." + ((g >> 24) & 0xff);
            }
            return base + "|" + gw;
        } catch (Exception e) {
            return "";
        }
    }

    static String decryptToken(String stored) {
        if (stored == null) return "";
        try {
            KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
            ks.load(null);
            SecretKey key = (SecretKey) ks.getKey("labcontrol_token_key", null);
            if (key == null) return "";
            String[] parts = stored.split(":");
            if (parts.length != 2) return "";
            Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
            c.init(Cipher.DECRYPT_MODE, key,
                    new GCMParameterSpec(128, Base64.decode(parts[0], Base64.NO_WRAP)));
            return new String(c.doFinal(Base64.decode(parts[1], Base64.NO_WRAP)), "UTF-8").trim();
        } catch (Exception e) {
            return "";
        }
    }
}
