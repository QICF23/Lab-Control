package com.labcontrol.app;

import android.animation.ObjectAnimator;
import android.Manifest;
import android.app.Activity;
import android.content.pm.PackageManager;
import android.hardware.biometrics.BiometricManager;
import android.hardware.biometrics.BiometricPrompt;
import android.os.CancellationSignal;
import android.view.WindowInsets;
import android.app.AlertDialog;
import android.app.Dialog;
import android.content.Context;
import android.content.DialogInterface;
import android.content.SharedPreferences;
import android.content.res.ColorStateList;
import android.widget.ProgressBar;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.net.DhcpInfo;
import android.net.wifi.WifiManager;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputType;
import android.text.SpannableString;
import android.text.Spanned;
import android.text.style.ReplacementSpan;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.animation.LinearInterpolator;
import android.widget.Button;
import android.widget.EditText;
import android.widget.ImageButton;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.PopupMenu;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.BufferedReader;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.NetworkInterface;
import java.net.Socket;
import java.net.URL;
import java.nio.charset.Charset;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Enumeration;
import java.util.List;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;
import java.util.concurrent.atomic.AtomicLong;
import android.content.res.Configuration;
import android.graphics.drawable.RippleDrawable;
import android.os.Build;
import android.util.Base64;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.view.MotionEvent;
import android.widget.HorizontalScrollView;
import java.security.KeyStore;
import java.text.SimpleDateFormat;
import java.util.Comparator;
import java.util.Date;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import java.util.TreeSet;
import javax.crypto.Cipher;
import javax.crypto.Mac;
import javax.crypto.spec.SecretKeySpec;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.SecretKeyFactory;
import javax.crypto.spec.GCMParameterSpec;
import javax.crypto.spec.PBEKeySpec;
import android.animation.AnimatorListenerAdapter;
import android.animation.ValueAnimator;
import java.util.HashMap;
import java.util.Map;
import android.app.Notification;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Intent;
import android.view.HapticFeedbackConstants;
import java.security.MessageDigest;
import java.security.SecureRandom;

public class MainActivity extends Activity {

    int BG, SURFACE, INK, MUTED, LINE, ACCENT, ACCENT_SOFT, NEUTRAL_SOFT,
            OK, OK_SOFT, BAD, BAD_SOFT, WARN, WARN_SOFT, FIELD_BG, FIELD_BORDER;
    int TOUCH, ROW, SMALL; // tap-target sizes, set once density is known
    static final String TOKEN_KEY_ALIAS = "labcontrol_token_key";
    int filterStatus = 0;          // 0 all, 1 online, 2 offline
    String filterGroup = null;     // null = all groups
    boolean selectMode = false;
    final Set<Pc> selected = new HashSet<Pc>();
    static final int PORT = 8765;
    static final int REQ_PICK_FILE = 7001;
    static final long MAX_FILE_BYTES = 200L * 1024 * 1024;
    // Agent version bundled with this app release. The app also
    // checks updates/latest.json in the project repository, so an
    // agent-only release published there shows the update badge and
    // can be sent to the PCs without an app update. The PC still
    // verifies the RSA signature before installing anything.
    static final String BUNDLED_AGENT_VERSION = "7.0.1";
    static final String LATEST_AGENT_URL =
            "https://raw.githubusercontent.com/QICF23/Lab-Control/main/updates/latest.json";
    // Newest agent version seen in latest.json (persisted), "" if none.
    volatile String latestAgentVersion = "";
    volatile long latestAgentCheckedAt = 0;
    volatile boolean latestAgentFetchRunning = false;
    // Agents before 5.30 carry the broken swap script (timeout.exe
    // waits that never wait inside a service), so sending them an
    // app update can leave the PC not answering. Never update those
    // from the app; they need LabControlSetup.exe once, after which every
    // update comes from the app safely.
    static final String MIN_SAFE_UPDATER_VERSION = "5.30";
    static volatile boolean agentUpdateRunning = false;
    static volatile boolean fileUploadRunning = false;
    static String agentSourceUrl(String version) {
        return "https://raw.githubusercontent.com/QICF23/Lab-Control/main/updates/"
                + version + "/LabControlAgent.cs";
    }
    static String agentSignatureUrl(String version) {
        return "https://raw.githubusercontent.com/QICF23/Lab-Control/main/updates/"
                + version + "/LabControlAgent.cs.sig";
    }
    volatile String cachedToken = null;
    boolean pickingFile = false;
    android.net.Uri lastDownloadsUri;
    java.io.File lastDownloadsFile;
    List<Pc> pendingUploadTargets; // PCs chosen for the next file send
    Runnable pendingUploadDone;  // refresh the file list after an upload

    static class Job {
        final String action;
        volatile boolean cancelled = false;
        volatile HttpURLConnection conn;
        Job(String action) { this.action = action; }
    }

    static class Pc {
        volatile String name, ip, mac = "", msg = "", group = "", net = ""; // net = Wi-Fi network key
        volatile int status = 0; // 0 unknown, 1 on, 2 off, 4 wrong password
        volatile long lastSeen = 0;
        volatile Boolean locked = null; // null = unknown
        volatile String agentVersion = ""; // last agent version the PC reported
        volatile boolean agentNoVersion = false; // answered, but reported no version
        volatile Job job;  // non-null while an action is running on this PC
        Pc(String name, String ip, String mac) { this.name = name; this.ip = ip; this.mac = mac; }
    }

    static class Result {
        boolean reachable, ok, authFail;
        String message = "", pcName = "", mac = "", agentVersion = "";
        boolean agentVersionPresent = false;
        Boolean locked = null;
    }

    final List<Pc> pcs = new java.util.concurrent.CopyOnWriteArrayList<Pc>();
    final ExecutorService pool = Executors.newCachedThreadPool();
    final Handler ui = new Handler(Looper.getMainLooper());
    SharedPreferences prefs;
    boolean sessionUnlocked = false;
    boolean preserveSessionOnRecreate = false;
    boolean mainBuilt = false;
    View gateOverlay;
    ScrollView mainScroll;
    int restoreScrollY = 0;
    final List<Dialog> openDialogs = new ArrayList<Dialog>();

    void trackDialog(final Dialog d) {
        if (d == null || openDialogs.contains(d)) return;
        openDialogs.add(d);
        d.setOnDismissListener(new DialogInterface.OnDismissListener() {
            public void onDismiss(DialogInterface di) { openDialogs.remove(d); }
        });
    }
    boolean uiAlive() { return !isFinishing() && !isDestroyed(); }
    void dismissSafe(Dialog d) {
        if (d != null && d.isShowing()) { try { d.dismiss(); } catch (Exception ignored) {} }
    }

    class TrackedBuilder extends AlertDialog.Builder {
        TrackedBuilder(Context c) { super(c); }
        @Override public AlertDialog create() {
            AlertDialog d = super.create();
            trackDialog(d);
            return d;
        }
        @Override public AlertDialog show() {
            AlertDialog d = super.show();
            trackDialog(d);
            return d;
        }
    }

    final List<Dialog> hiddenDialogs = new ArrayList<Dialog>();

    void hideAllDialogs() {
        hiddenDialogs.clear();
        for (Dialog d : new ArrayList<Dialog>(openDialogs)) {
            try {
                if (d.isShowing()) { d.hide(); hiddenDialogs.add(d); }
            } catch (Exception ignored) {}
        }
    }

    void restoreHiddenDialogs() {
        for (Dialog d : new ArrayList<Dialog>(hiddenDialogs)) {
            try { d.show(); } catch (Exception ignored) {}
        }
        hiddenDialogs.clear();
    }
    LinearLayout listLayout;
    TextView statsView;
    TextView menuBadge; // red update count on the hamburger button
    ImageButton themeBtn;
    final AtomicInteger refreshPending = new AtomicInteger(0);
    WifiManager.MulticastLock multicastLock;
    volatile boolean discovering = false;

    int dp(int v) { return Math.round(v * getResources().getDisplayMetrics().density); }
    int dialogScrollHeight(int wantedDp) {
        int cap = (int) (getResources().getDisplayMetrics().heightPixels * 0.55f);
        return Math.min(dp(wantedDp), cap);
    }

    // Visible text in the chosen app language (Bengali by default).
    String t(String bengali, String english) { return I18n.t(this, bengali, english); }

    GradientDrawable rounded(int color, int radiusDp) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(dp(radiusDp));
        return g;
    }

    GradientDrawable bordered(int color, int radiusDp) {
        GradientDrawable g = rounded(color, radiusDp);
        g.setStroke(Math.max(1, dp(1)), LINE);
        return g;
    }

    TextView text(String s, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.DEFAULT_BOLD);
        return t;
    }

    Drawable icon(int res, int tint, int sizeDp) {
        Drawable d = getDrawable(res).mutate();
        d.setTint(tint);
        d.setBounds(0, 0, dp(sizeDp), dp(sizeDp));
        return d;
    }

    // Inline icon span: Android anchors a left compound drawable to the
    // button edge while centering only the text, so icon and label drift
    // apart. Putting the icon inside the text makes icon+gap+label one
    // centered group on every button width.
    static class IconSpan extends ReplacementSpan {
        final Drawable d; final int w, h;
        IconSpan(Drawable d, int w, int h) { this.d = d; this.w = w; this.h = h; }
        public int getSize(Paint paint, CharSequence text, int start, int end, Paint.FontMetricsInt fm) {
            if (fm != null) {
                int half = h / 2;
                fm.ascent = Math.min(fm.ascent, -half);
                fm.descent = Math.max(fm.descent, half);
                fm.top = Math.min(fm.top, -half);
                fm.bottom = Math.max(fm.bottom, half);
            }
            return w;
        }
        public void draw(Canvas canvas, CharSequence text, int start, int end,
                         float x, int top, int y, int bottom, Paint paint) {
            int cy = (top + bottom) / 2;
            canvas.save();
            canvas.translate(x, cy - h / 2f);
            d.setBounds(0, 0, w, h);
            d.draw(canvas);
            canvas.restore();
        }
    }

    static class GapSpan extends ReplacementSpan {
        final int w;
        GapSpan(int w) { this.w = w; }
        public int getSize(Paint paint, CharSequence text, int start, int end, Paint.FontMetricsInt fm) { return w; }
        public void draw(Canvas canvas, CharSequence text, int start, int end,
                         float x, int top, int y, int bottom, Paint paint) { }
    }

    void setIconLabel(Button b, String label, int iconRes, int tint, int iconDp) {
        b.setCompoundDrawables(null, null, null, null);
        SpannableString ss = new SpannableString("\uFFFC\uFFFC" + label);
        ss.setSpan(new IconSpan(icon(iconRes, tint, iconDp), dp(iconDp), dp(iconDp)),
                0, 1, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        ss.setSpan(new GapSpan(dp(8)), 1, 2, Spanned.SPAN_EXCLUSIVE_EXCLUSIVE);
        b.setText(ss);
        b.setContentDescription(label);
    }

    Drawable ripple(Drawable content) {
        return new RippleDrawable(ColorStateList.valueOf(nightMode ? 0x33FFFFFF : 0x33000000), content, null);
    }

    Button baseButton(String label, int textColor, int bg, boolean border) {
        Button b = new Button(this);
        b.setText(label);
        b.setTextSize(14);
        b.setAllCaps(false);
        b.setTextColor(textColor);
        b.setBackground(ripple(border ? bordered(bg, 12) : rounded(bg, 12)));
        b.setMinHeight(0);
        b.setMinimumHeight(0);
        b.setMinWidth(0);
        b.setMinimumWidth(0);
        b.setStateListAnimator(null);
        b.setElevation(0);
        b.setPadding(dp(8), 0, dp(8), 0);
        b.setGravity(Gravity.CENTER);
        return b;
    }

    // Keep the 3 quick-action labels fully visible on one line. Framework
    // autosize does not count the icon/gap ReplacementSpans in the label,
    // so it kept 14sp and "Shut down all" clipped on the right. Measure
    // the longest label ourselves (icon + gap + padding included) and set
    // one shared text size for all three buttons.
    void fitQuickRow(Button[] buttons, String[] labels) {
        float scaled = android.util.TypedValue.applyDimension(android.util.TypedValue.COMPLEX_UNIT_SP, 1f, getResources().getDisplayMetrics());
        int rowWidth = getResources().getDisplayMetrics().widthPixels
                - dp(32) - dp(16); // root padding + gaps between buttons
        float avail = rowWidth / 3f - dp(8) - dp(18) - dp(8) - dp(2);
        Paint p = new Paint();
        p.setTypeface(Typeface.DEFAULT_BOLD);
        p.setTextSize(14f * scaled);
        float widest = 0;
        for (String label : labels) widest = Math.max(widest, p.measureText(label));
        float sizeSp = 14f;
        if (widest > avail && widest > 0) sizeSp = Math.max(10f, 14f * avail / widest);
        for (Button b : buttons) {
            b.setSingleLine(true);
            b.setPadding(dp(4), 0, dp(4), 0);
            b.setTextSize(sizeSp);
        }
    }

    // Fit a row of dialog buttons: after layout, measure each label
    // against its button's real width (padding included) and set one
    // shared text size so every label shows fully on one line.
    void fitButtonRow(final Button[] buttons, final String[] labels,
                      final float maxSp) {
        buttons[0].post(new Runnable() {
            public void run() {
                float scaled = android.util.TypedValue.applyDimension(android.util.TypedValue.COMPLEX_UNIT_SP, 1f, getResources().getDisplayMetrics());
                Paint p = new Paint();
                float sizeSp = maxSp;
                for (int i = 0; i < buttons.length; i++) {
                    int avail = buttons[i].getWidth()
                            - buttons[i].getPaddingLeft()
                            - buttons[i].getPaddingRight() - dp(2);
                    // Icon + gap spans take room too; not counting them
                    // left "Set group name" wrapping to two lines.
                    CharSequence bt = buttons[i].getText();
                    if (bt != null && bt.toString().indexOf('\uFFFC') >= 0)
                        avail -= dp(18) + dp(8);
                    if (avail <= 0) continue;
                    p.setTypeface(buttons[i].getTypeface());
                    p.setTextSize(maxSp * scaled);
                    float w = p.measureText(labels[i]);
                    if (w > avail && w > 0)
                        sizeSp = Math.min(sizeSp, maxSp * avail / w);
                }
                sizeSp = Math.max(9f, sizeSp);
                for (Button b : buttons) {
                    b.setSingleLine(true);
                    b.setEllipsize(null);
                    b.setTextSize(sizeSp);
                }
            }
        });
    }

    Button filledButton(String label, int iconRes) {
        Button b = baseButton(label, ACCENT, ACCENT_SOFT, false);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        if (iconRes != 0) setIconLabel(b, label, iconRes, ACCENT, 18);
        return b;
    }

    Button softButton(String label, int iconRes) {
        Button b = baseButton(label, ACCENT, ACCENT_SOFT, false);
        b.setTypeface(Typeface.DEFAULT_BOLD);
        if (iconRes != 0) setIconLabel(b, label, iconRes, ACCENT, 18);
        return b;
    }

    Button neutralButton(String label, int iconRes) {
        Button b = baseButton(label, INK, SURFACE, true);
        if (iconRes != 0) setIconLabel(b, label, iconRes, MUTED, 18);
        return b;
    }

    LinearLayout.LayoutParams blp2(LinearLayout.LayoutParams src) {
        return new LinearLayout.LayoutParams(src.width, src.height);
    }

    ImageButton colorIconButton(int res, int tint, int bg, String desc) {
        ImageButton b = new ImageButton(this);
        b.setImageDrawable(icon(res, tint, 20));
        b.setContentDescription(desc);
        GradientDrawable g = rounded(bg, 12);
        b.setBackground(ripple(g));
        b.setPadding(dp(10), dp(10), dp(10), dp(10));
        b.setStateListAnimator(null);
        b.setElevation(0);
        return b;
    }

    ImageButton iconButton(int res, String desc) {
        ImageButton b = new ImageButton(this);
        b.setImageDrawable(icon(res, INK, 22));
        b.setContentDescription(desc);
        b.setBackground(ripple(rounded(0x00000000, 12)));
        b.setPadding(dp(13), dp(13), dp(13), dp(13));
        b.setStateListAnimator(null);
        b.setElevation(0);
        return b;
    }

    LinearLayout.LayoutParams lp(int w, int h, int weight) {
        return new LinearLayout.LayoutParams(w, h, weight);
    }

    LinearLayout.LayoutParams lpTop(int w, int h, int weight, int topDp) {
        LinearLayout.LayoutParams p = lp(w, h, weight);
        p.topMargin = dp(topDp);
        return p;
    }

    View gap(int wDp) { return new View(this); }

    EditText field(String hint, boolean password) {
        EditText e = new EditText(this);
        e.setHint(hint);
        e.setTextSize(15);
        e.setTextColor(INK);
        e.setHintTextColor(MUTED);
        GradientDrawable bg = bordered(FIELD_BG, 11);
        bg.setStroke(dp(1), FIELD_BORDER);
        e.setBackground(bg);
        e.setPadding(dp(13), dp(11), dp(13), dp(11));
        e.setSingleLine(true);
        if (password) e.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_PASSWORD);
        return e;
    }

    // PIN field with a show/hide eye button, same look/behaviour as the
    // token eye button.
    LinearLayout pinRow(final EditText f, int height) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(f, lp(0, height, 1));
        final ImageButton eyeBtn = iconButton(R.drawable.ic_eye, t("PIN দেখুন", "Show PIN"));
        LinearLayout.LayoutParams elp = lp(TOUCH, height > 0 ? height : TOUCH, 0);
        elp.leftMargin = dp(6);
        row.addView(eyeBtn, elp);
        final boolean[] shown = {false};
        eyeBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                shown[0] = !shown[0];
                int sel = f.getSelectionStart();
                int grav = f.getGravity();
                f.setInputType(InputType.TYPE_CLASS_NUMBER | (shown[0]
                        ? 0 : InputType.TYPE_NUMBER_VARIATION_PASSWORD));
                f.setGravity(grav);
                if (sel >= 0) f.setSelection(Math.min(sel, f.getText().length()));
                eyeBtn.setImageDrawable(icon(shown[0] ? R.drawable.ic_eye_off : R.drawable.ic_eye, INK, 22));
                eyeBtn.setContentDescription(shown[0] ? t("PIN লুকান", "Hide PIN") : t("PIN দেখুন", "Show PIN"));
            }
        });
        return row;
    }

    final Runnable autoRefresh = new Runnable() {
        public void run() {
            refreshAll();
            ui.postDelayed(this, 30000);
        }
    };

    @Override
    protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        // Preserve the open session only for an in-app configuration rebuild
        // (theme switch). Backgrounding must always restore behind the PIN gate.
        out.putBoolean("session_unlocked", sessionUnlocked && preserveSessionOnRecreate);
        out.putInt("filter_status", filterStatus);
        out.putString("filter_group", filterGroup);
        if (mainScroll != null) out.putInt("scroll_y", mainScroll.getScrollY());
        if (pendingUploadTargets != null) {
            StringBuilder sb = new StringBuilder();
            for (Pc pc : pendingUploadTargets) {
                if (sb.length() > 0) sb.append(",");
                sb.append(pc.ip);
            }
            out.putString("pending_upload_ips", sb.toString());
        }
    }

    protected void onCreate(Bundle saved) {
        setTheme(resolveNight() ? android.R.style.Theme_Material_NoActionBar
                              : android.R.style.Theme_Material_Light_NoActionBar);
        super.onCreate(saved);
        applyPalette();
        applySystemBarAppearance();
        TOUCH = dp(40); ROW = dp(44); SMALL = dp(36);
        prefs = getSharedPreferences("labcontrol", MODE_PRIVATE);
        latestAgentVersion = prefs.getString("latest_agent_version", "");
        latestAgentCheckedAt = prefs.getLong("latest_agent_checked_at", 0);
        applySecureFlag();
        // Restore the UI state from the instance bundle first, then durable
        // preferences. This also survives process recreation by Android.
        if (saved != null) {
            sessionUnlocked = saved.getBoolean("session_unlocked", false);
            filterStatus = saved.getInt("filter_status", prefs.getInt("ui_filter_status", 0));
            filterGroup = saved.containsKey("filter_group") ? saved.getString("filter_group") : prefs.getString("ui_filter_group", null);
            restoreScrollY = saved.getInt("scroll_y", prefs.getInt("ui_scroll_y", 0));
        } else {
            sessionUnlocked = !pinSet();
            filterStatus = prefs.getInt("ui_filter_status", 0);
            filterGroup = prefs.getString("ui_filter_group", null);
            restoreScrollY = prefs.getInt("ui_scroll_y", 0);
        }
        removeProfiles();
        migrateToken();
        load();
        if (saved != null && saved.getString("pending_upload_ips") != null) {
            pendingUploadTargets = new ArrayList<Pc>();
            for (String ip : saved.getString("pending_upload_ips").split(",")) {
                Pc pc = findByIp(ip);
                if (pc != null) pendingUploadTargets.add(pc);
            }
        }
        ScheduleReceiver.arm(this);
        requestNotificationPermission();
        if (pinSet() && !sessionUnlocked) { showPinGate(); return; }
        sessionUnlocked = true;
        buildMainUi();
    }

    @Override
    protected void onDestroy() {
        ui.removeCallbacks(autoRefresh);
        ui.removeCallbacksAndMessages(null);
        for (Dialog d : new ArrayList<Dialog>(openDialogs)) dismissSafe(d);
        openDialogs.clear();
        hiddenDialogs.clear();
        releaseMulticast();
        super.onDestroy();
    }

    @Override
    public void onBackPressed() {
        if (selectMode) { exitSelect(); return; }
        super.onBackPressed();
    }

    void buildMainUi() {
        mainBuilt = true;

        LinearLayout screen = new LinearLayout(this);
        screen.setOrientation(LinearLayout.VERTICAL);
        screen.setBackgroundColor(BG);

        // ---- sticky header ----
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.VERTICAL);
        header.setBackgroundColor(SURFACE);
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setGravity(Gravity.CENTER_VERTICAL);
        bar.setPadding(dp(4), dp(4), dp(4), dp(4));
        final ImageButton menuBtn = iconButton(R.drawable.ic_menu, t("মেনু", "Menu"));
        menuBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { showMenu(menuBtn); }
        });
        android.widget.FrameLayout menuWrap = new android.widget.FrameLayout(this);
        menuWrap.addView(menuBtn, new android.widget.FrameLayout.LayoutParams(TOUCH, TOUCH));
        menuBadge = text("", 10, Color.WHITE, true);
        menuBadge.setGravity(Gravity.CENTER);
        menuBadge.setPadding(dp(4), 0, dp(4), 0);
        menuBadge.setBackground(rounded(0xFFE53935, 9));
        menuBadge.setVisibility(View.GONE);
        android.widget.FrameLayout.LayoutParams mbp =
                new android.widget.FrameLayout.LayoutParams(-2, dp(16));
        mbp.gravity = Gravity.TOP | Gravity.END;
        mbp.topMargin = dp(2);
        menuWrap.addView(menuBadge, mbp);
        bar.addView(menuWrap, lp(TOUCH, TOUCH, 0));
        LinearLayout titleBox = new LinearLayout(this);
        titleBox.setOrientation(LinearLayout.VERTICAL);
        LinearLayout.LayoutParams tbp = lp(0, -2, 1);
        tbp.leftMargin = dp(2);
        bar.addView(titleBox, tbp);
        titleBox.addView(text("Lab Control", 17, INK, true));
        statsView = text(t("অবস্থা যাচাই হচ্ছে…", "Checking status…"), 12, MUTED, false);
        titleBox.addView(statsView);
        themeBtn = iconButton(themeIconRes(), t("থিম", "Theme"));
        themeBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { themeDialog(); }
        });
        bar.addView(themeBtn, lp(TOUCH, TOUCH, 0));
        header.addView(bar);
        View hairline = new View(this);
        hairline.setBackgroundColor(LINE);
        header.addView(hairline, lp(-1, Math.max(1, dp(1)), 0));
        screen.addView(header, lp(-1, -2, 0));

        // ---- pull-to-refresh: an icon grows out from under the menu bar (15) ----
        pullIcon = new ImageView(this);
        pullIcon.setImageDrawable(icon(R.drawable.ic_refresh, ACCENT, 22));
        pullBar = new LinearLayout(this);
        pullBar.setOrientation(LinearLayout.VERTICAL);
        pullBar.setGravity(Gravity.CENTER);
        pullBar.addView(pullIcon, lp(dp(22), dp(22), 0));
        pullBar.setLayoutParams(lp(-1, 0, 0));
        screen.addView(pullBar);

        final float[] downY = {0f};
        final boolean[] pulling = {false};
        final ScrollView scroll = new ScrollView(this) {
            private float interceptStartY;
            @Override
            public boolean onInterceptTouchEvent(MotionEvent e) {
                switch (e.getActionMasked()) {
                    case MotionEvent.ACTION_DOWN:
                        interceptStartY = e.getY();
                        break;
                    case MotionEvent.ACTION_MOVE:
                        // a real pull-down: take the gesture over from whatever
                        // child is under the finger (card, button, chip...) before
                        // its own click or long-press can fire
                        if (getScrollY() == 0 && e.getY() - interceptStartY > dp(16)) {
                            return true;
                        }
                        break;
                }
                return super.onInterceptTouchEvent(e);
            }
        };
        mainScroll = scroll;
        scroll.setFillViewport(true);
        if (restoreScrollY > 0) {
            final int y = restoreScrollY;
            final android.view.ViewTreeObserver.OnGlobalLayoutListener restoreListener =
                    new android.view.ViewTreeObserver.OnGlobalLayoutListener() {
                public void onGlobalLayout() {
                    if (scroll.getHeight() <= 0 || scroll.getChildCount() == 0) return;
                    int max = Math.max(0, scroll.getChildAt(0).getHeight() - scroll.getHeight());
                    scroll.scrollTo(0, Math.min(y, max));
                    scroll.getViewTreeObserver().removeOnGlobalLayoutListener(this);
                }
            };
            scroll.getViewTreeObserver().addOnGlobalLayoutListener(restoreListener);
        }
        scroll.setClipToPadding(false);
        scroll.setOnTouchListener(new View.OnTouchListener() {
            public boolean onTouch(View v, MotionEvent e) {
                switch (e.getActionMasked()) {
                    case MotionEvent.ACTION_DOWN:
                        downY[0] = e.getY();
                        pulling[0] = false;
                        break;
                    case MotionEvent.ACTION_MOVE: {
                        float dy = e.getY() - downY[0];
                        if (scroll.getScrollY() == 0 && dy > 0) {
                            pulling[0] = true;
                            setPullHeight((int) Math.min(dp(64), dy * 0.6f));
                            pullIcon.setRotation(dy * 3f);
                        }
                        break;
                    }
                    case MotionEvent.ACTION_UP:
                        v.performClick();
                    case MotionEvent.ACTION_CANCEL:
                        if (pulling[0]) {
                            pulling[0] = false;
                            if (pullBar.getLayoutParams().height >= dp(40)) startPullRefresh();
                            else animatePullHeight(0);
                        }
                        break;
                }
                return false;
            }
        });
        screen.addView(scroll, lp(-1, 0, 1));
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setPadding(dp(16), dp(16), dp(16), dp(28));
        scroll.addView(root);

        // (2) section label for the bulk actions
        root.addView(text(t("দ্রুত অ্যাকশন (সব পিসি)", "Quick actions (all PCs)"), 13, MUTED, true), lpTop(-1, -2, 0, 0));

        headline = filledButton(t("সব চালু ও আনলক", "Turn on & unlock all"), R.drawable.ic_power);
        headline.setTextSize(16);
        headline.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { bulkWakeClick(); }
        });
        root.addView(headline, lpTop(-1, dp(52), 0, 8));

        LinearLayout row1 = new LinearLayout(this);
        row1.setOrientation(LinearLayout.HORIZONTAL);
        root.addView(row1, lpTop(-1, -2, 0, 8));
        allUnlock = softButton(t("সব আনলক", "Unlock all"), R.drawable.ic_unlock);
        allUnlock.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { bulkClick("unlock"); } });
        allLock = neutralButton(t("সব লক", "Lock all"), R.drawable.ic_lock);
        allLock.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { bulkClick("lock"); } });
        allOff = baseButton(t("সব বন্ধ", "Shut down all"), BAD, BAD_SOFT, false);
        allOff.setTypeface(Typeface.DEFAULT_BOLD);
        setIconLabel(allOff, t("সব বন্ধ", "Shut down all"), R.drawable.ic_power, BAD, 18);
        allOff.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { bulkClick("shutdown"); } });
        fitQuickRow(new Button[]{allUnlock, allLock, allOff},
                new String[]{t("সব আনলক", "Unlock all"), t("সব লক", "Lock all"),
                        t("সব বন্ধ", "Shut down all")});
        row1.addView(allUnlock, lp(0, ROW, 1));
        row1.addView(gap(8), lp(dp(8), 1, 0));
        row1.addView(allLock, lp(0, ROW, 1));
        row1.addView(gap(8), lp(dp(8), 1, 0));
        row1.addView(allOff, lp(0, ROW, 1));

        android.widget.FrameLayout discoverWrap = new android.widget.FrameLayout(this);
        discoverBtn = neutralButton(t("নেটওয়ার্কে পিসি খুঁজুন", "Find PCs on the network"), R.drawable.ic_search);
        discoverBtn.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { discover(); } });
        discoverSpinner = new ProgressBar(this, null, android.R.attr.progressBarStyleSmall);
        discoverSpinner.setIndeterminateTintList(ColorStateList.valueOf(ACCENT));
        discoverSpinner.setVisibility(View.GONE);
        discoverWrap.addView(discoverBtn, new android.widget.FrameLayout.LayoutParams(-1, ROW));
        android.widget.FrameLayout.LayoutParams dsp =
                new android.widget.FrameLayout.LayoutParams(dp(20), dp(20));
        dsp.gravity = Gravity.CENTER;
        discoverSpinner.setTranslationX(dp(82)); // just right of the centred label
        discoverWrap.addView(discoverSpinner, dsp);
        root.addView(discoverWrap, lpTop(-1, ROW, 0, 8));

        LinearLayout listHeader = new LinearLayout(this);
        listHeader.setOrientation(LinearLayout.HORIZONTAL);
        listHeader.setGravity(Gravity.CENTER_VERTICAL);
        TextView listTitle = text(t("পিসিসমূহ", "PCs"), 15, INK, true);
        listHeader.addView(listTitle, lp(0, -2, 1));
        selectAllBox = new ImageView(this);
        selectAllBox.setPadding(dp(2), dp(2), dp(2), dp(2));
        selectAllBox.setBackground(ripple(rounded(0x00000000, 6)));
        selectAllBox.setContentDescription(t("সব নির্বাচন করুন", "Select all"));
        selectAllBox.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { toggleSelectAll(); }
        });
        LinearLayout.LayoutParams sab = lp(dp(22), dp(22), 0);
        listHeader.addView(selectAllBox, sab);
        root.addView(listHeader, lpTop(-1, -2, 0, 22));
        listLayout = new LinearLayout(this);
        listLayout.setOrientation(LinearLayout.VERTICAL);
        root.addView(listLayout, lpTop(-1, -2, 0, 10));

        setContentView(screen);
        applyBarInsets(screen, 0, 0, 0, 0);
        render();
        // (14/13) first-run wizard when there is nothing set up yet
        if (!prefs.getBoolean("setup_done", false) && pcs.isEmpty()) {
            ui.postDelayed(new Runnable() { public void run() { setupWizard(0); } }, 400);
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        if (pinSet() && !sessionUnlocked) {
            hideAllDialogs();
            showPinGate();
            return;
        }
        ui.removeCallbacks(autoRefresh);
        ui.post(autoRefresh);
    }

    void persistUiState() {
        if (prefs == null) return;
        SharedPreferences.Editor e = prefs.edit()
                .putInt("ui_filter_status", filterStatus)
                .putInt("ui_scroll_y", mainScroll != null ? mainScroll.getScrollY() : restoreScrollY);
        if (filterGroup == null) e.remove("ui_filter_group");
        else e.putString("ui_filter_group", filterGroup);
        e.apply();
    }

    @Override
    protected void onPause() {
        persistUiState();
        super.onPause();
        ui.removeCallbacks(autoRefresh);
    }

    @Override
    protected void onStop() {
        super.onStop();
        // A theme change recreates this Activity while the user remains inside
        // the app. Do not treat that configuration recreation as leaving it.
        if (preserveSessionOnRecreate || pickingFile) {
            persistUiState();
            return;
        }
        // Leaving the app re-locks it.
        persistUiState();
        if (pinSet()) sessionUnlocked = false;
    }

    void applySecureFlag() {
        // No FLAG_SECURE: screenshots inside the app must work. The lock
        // gate overlay covers the screen whenever the app is re-entered.
        getWindow().clearFlags(android.view.WindowManager.LayoutParams.FLAG_SECURE);
    }

    // ---------- app lock (PIN) ----------
    // The PIN hash is PBKDF2 (pin_hash_v2), not a single SHA-256 round:
    // a 4-6 digit PIN falls to an offline guess in seconds against a
    // fast hash if the preferences are ever extracted. Backups are off
    // (allowBackup=false), and the slow hash covers the rest. Hashes
    // saved by older versions (pin_hash) still verify and are upgraded
    // to pin_hash_v2 on the first successful entry, so no PIN breaks.
    static final int PIN_PBKDF2_ITERATIONS = 100000;

    boolean pinSet() {
        return prefs != null && (prefs.getString("pin_hash_v2", null) != null
                || prefs.getString("pin_hash", null) != null);
    }

    // Legacy single-round hash, kept only to verify old PINs once.
    String hashPin(String pin, byte[] salt) {
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            md.update(salt);
            md.update(pin.getBytes("UTF-8"));
            return Base64.encodeToString(md.digest(), Base64.NO_WRAP);
        } catch (Exception e) {
            return "";
        }
    }

    byte[] hashPinV2(String pin, byte[] salt) throws Exception {
        PBEKeySpec spec = new PBEKeySpec(pin.toCharArray(), salt,
                PIN_PBKDF2_ITERATIONS, 256);
        try {
            return SecretKeyFactory.getInstance("PBKDF2WithHmacSHA256")
                    .generateSecret(spec).getEncoded();
        } finally {
            spec.clearPassword();
        }
    }

    void setPin(String pin) {
        // FLAG_SECURE applied after saving below
        byte[] salt = new byte[16];
        new SecureRandom().nextBytes(salt);
        String saltB64 = Base64.encodeToString(salt, Base64.NO_WRAP);
        try {
            prefs.edit().putString("pin_salt", saltB64)
                    .putString("pin_hash_v2", Base64.encodeToString(
                            hashPinV2(pin, salt), Base64.NO_WRAP))
                    .remove("pin_hash").apply();
        } catch (Exception e) {
            // No silent weak-hash downgrade; keep any existing PIN.
            ui.post(new Runnable() { public void run() {
                toast(t("PIN সংরক্ষণ হয়নি, আবার চেষ্টা করুন", "PIN was not saved, please try again")); } });
            return;
        }
        applySecureFlag();
    }

    boolean checkPin(String pin) {
        String saltB64 = prefs.getString("pin_salt", null);
        if (saltB64 == null) return false;
        byte[] salt = Base64.decode(saltB64, Base64.NO_WRAP);
        String hashV2 = prefs.getString("pin_hash_v2", null);
        if (hashV2 != null) {
            try {
                return MessageDigest.isEqual(hashPinV2(pin, salt),
                        Base64.decode(hashV2, Base64.NO_WRAP));
            } catch (Exception e) {
                return false;
            }
        }
        String hashB64 = prefs.getString("pin_hash", null);
        if (hashB64 == null) return false;
        boolean ok = MessageDigest.isEqual(
                hashPin(pin, salt).getBytes(Charset.forName("UTF-8")),
                hashB64.getBytes(Charset.forName("UTF-8")));
        if (ok) {
            // Upgrade the stored hash in place; same salt, same PIN.
            try {
                prefs.edit().putString("pin_hash_v2", Base64.encodeToString(
                        hashPinV2(pin, salt), Base64.NO_WRAP))
                        .remove("pin_hash").apply();
            } catch (Exception ignored) {}
        }
        return ok;
    }

    interface PinCallback { void result(boolean ok); }
    void checkPinAsync(final String pin, final PinCallback cb) {
        pool.execute(new Runnable() {
            public void run() {
                final boolean ok = checkPin(pin);
                ui.post(new Runnable() { public void run() { if (uiAlive()) cb.result(ok); } });
            }
        });
    }
    void setPinAsync(final String pin, final Runnable done) {
        pool.execute(new Runnable() {
            public void run() {
                setPin(pin);
                if (done != null) ui.post(new Runnable() {
                    public void run() { if (uiAlive()) done.run(); } });
            }
        });
    }
    // PIN brute-force lockout, persisted across restarts.
    long pinLockRemainingMs() {
        return Math.max(0, prefs.getLong("pin_lock_until", 0) - System.currentTimeMillis());
    }
    void pinAttemptFailed() {
        int fails = prefs.getInt("pin_fails", 0) + 1;
        long until = 0;
        if (fails >= 5) until = System.currentTimeMillis()
                + Math.min(300000L, 30000L << Math.min(3, fails - 5));
        prefs.edit().putInt("pin_fails", fails).putLong("pin_lock_until", until).apply();
    }
    void pinAttemptSucceeded() {
        prefs.edit().remove("pin_fails").remove("pin_lock_until").apply();
    }

    void clearPin() {
        prefs.edit().remove("pin_salt").remove("pin_hash")
                .remove("pin_hash_v2").apply();
        applySecureFlag();
    }

    // Full-screen gate shown instead of the main UI until the right PIN is entered.
    void showPinGate() {
        LinearLayout v = new LinearLayout(this);
        v.setOrientation(LinearLayout.VERTICAL);
        v.setGravity(Gravity.TOP | Gravity.CENTER_HORIZONTAL);
        v.setBackgroundColor(BG);
        v.setPadding(dp(32), dp(72), dp(32), dp(32));

        ImageView iv = new ImageView(this);
        iv.setImageDrawable(icon(R.drawable.ic_lock, ACCENT, 40));
        LinearLayout.LayoutParams ivp = lp(dp(40), dp(40), 0);
        ivp.gravity = Gravity.CENTER_HORIZONTAL;
        v.addView(iv, ivp);

        TextView t = text(t("অ্যাপ লক করা আছে", "App is locked"), 17, INK, true);
        t.setGravity(Gravity.CENTER);
        v.addView(t, lpTop(-1, -2, 0, 16));
        TextView sub = text(biometricAvailable()
                ? t("PIN দিন, অথবা ডান পাশের ফিঙ্গারপ্রিন্ট আইকনে চাপ দিন", "Enter your PIN, or tap the fingerprint icon on the right")
                : t("PIN দিয়ে আনলক করুন", "Unlock with your PIN"), 13, MUTED, false);
        sub.setGravity(Gravity.CENTER);
        v.addView(sub, lpTop(-1, -2, 0, 6));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        final EditText pinF = field(t("PIN দিন", "Enter PIN"), false);
        pinF.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        pinF.setGravity(Gravity.CENTER);
        row.addView(pinRow(pinF, ROW), lp(0, ROW, 1));
        if (biometricAvailable()) {
            ImageButton finger = new ImageButton(this);
            finger.setImageDrawable(icon(R.drawable.ic_fingerprint, Color.WHITE, 26));
            finger.setBackground(ripple(rounded(ACCENT, 12)));
            finger.setContentDescription(t("ফিঙ্গারপ্রিন্ট দিয়ে আনলক", "Unlock with fingerprint"));
            finger.setOnClickListener(new View.OnClickListener() {
                public void onClick(View vv) { tryBiometricUnlock(); }
            });
            LinearLayout.LayoutParams fp = lp(dp(52), ROW, 0);
            fp.leftMargin = dp(10);
            row.addView(finger, fp);
        }
        v.addView(row, lpTop(-1, -2, 0, 18));

        Button go = filledButton(t("আনলক", "Unlock"), 0);
        go.setOnClickListener(new View.OnClickListener() {
            public void onClick(View vv) {
                String val = pinF.getText().toString().trim();
                if (val.isEmpty()) { toast(t("একটি পিন দিন", "Enter a PIN")); return; }
                long wait = pinLockRemainingMs();
                if (wait > 0) {
                    toast(t("অনেকবার ভুল PIN হয়েছে। ", "Too many wrong PINs. Wait ")
                            + ((wait + 999) / 1000) + t(" সেকেন্ড অপেক্ষা করুন", " seconds"));
                    return;
                }
                checkPinAsync(val, new PinCallback() {
                    public void result(boolean ok) {
                        if (ok) { pinAttemptSucceeded(); unlockSession(); }
                        else {
                            pinAttemptFailed();
                            toast(t("ভুল PIN", "Wrong PIN"));
                            pinF.setText("");
                        }
                    }
                });
            }
        });
        v.addView(go, lpTop(-1, ROW, 0, 12));
        // keep the unlock button reachable above the keyboard
        android.widget.ScrollView gateScroll = new android.widget.ScrollView(this);
        gateScroll.setBackgroundColor(BG);
        gateScroll.setFillViewport(true);
        v.setLayoutParams(new android.widget.ScrollView.LayoutParams(-1, -2));
        gateScroll.addView(v);
        View gateRoot = gateScroll;

        if (mainBuilt) {
            // Overlay above the preserved screen; unlock removes it and the
            // previous screen is exactly as it was left.
            if (gateOverlay != null && gateOverlay.getParent() != null)
                ((ViewGroup) gateOverlay.getParent()).removeView(gateOverlay);
            gateOverlay = gateRoot;
            addContentView(gateRoot, new ViewGroup.LayoutParams(-1, -1));
        } else {
            setContentView(gateRoot);
        }
        gateRoot.setClickable(true);
        gateRoot.setFocusable(true);
        applyBarInsets(gateRoot, 0, 0, 0, 0);
        if (android.os.Build.VERSION.SDK_INT >= 30) {
            gateRoot.setOnApplyWindowInsetsListener(new View.OnApplyWindowInsetsListener() {
                public WindowInsets onApplyWindowInsets(View view, WindowInsets insets) {
                    int ime = insets.getInsets(WindowInsets.Type.ime()).bottom;
                    int bars = insets.getInsets(WindowInsets.Type.systemBars()).bottom;
                    int top = insets.getInsets(WindowInsets.Type.systemBars()).top;
                    view.setPadding(0, top, 0, Math.max(ime, bars));
                    return insets;
                }
            });
            gateRoot.requestApplyInsets();
        }
        if (biometricAvailable()) tryBiometricUnlock();
    }

    void unlockSession() {
        sessionUnlocked = true;
        restoreHiddenDialogs();
        if (gateOverlay != null && gateOverlay.getParent() != null)
            ((ViewGroup) gateOverlay.getParent()).removeView(gateOverlay);
        gateOverlay = null;
        if (!mainBuilt) buildMainUi();
        ui.removeCallbacks(autoRefresh);
        ui.post(autoRefresh);
    }

    // ---------- app lock (fingerprint, PIN stays as fallback) ----------
    boolean biometricAvailable() {
        if (Build.VERSION.SDK_INT < 28) return false;
        if (Build.VERSION.SDK_INT >= 29) {
            BiometricManager bm = (BiometricManager) getSystemService(BIOMETRIC_SERVICE);
            return bm != null && bm.canAuthenticate() == BiometricManager.BIOMETRIC_SUCCESS;
        }
        return true; // API 28: no canAuthenticate(); the prompt errors out if unusable
    }

    void tryBiometricUnlock() {
        if (Build.VERSION.SDK_INT < 28 || sessionUnlocked) return;
        try {
            BiometricPrompt prompt = new BiometricPrompt.Builder(this)
                    .setTitle(t("ফিঙ্গারপ্রিন্ট দিয়ে আনলক", "Unlock with fingerprint"))
                    .setSubtitle(t("অথবা PIN ব্যবহার করুন", "Or use your PIN"))
                    .setNegativeButton(t("PIN ব্যবহার করুন", "Use PIN"), getMainExecutor(),
                            new DialogInterface.OnClickListener() {
                                public void onClick(DialogInterface di, int w) {
                                    // stay on the PIN gate
                                }
                            })
                    .build();
            prompt.authenticate(new CancellationSignal(), getMainExecutor(),
                    new BiometricPrompt.AuthenticationCallback() {
                        @Override
                        public void onAuthenticationSucceeded(
                                BiometricPrompt.AuthenticationResult result) {
                            unlockSession();
                        }
                        // onAuthenticationError / onAuthenticationFailed:
                        // do nothing, the PIN field stays usable as fallback.
                    });
        } catch (Exception ignored) {
            // no usable biometric hardware/enrollment: PIN fallback remains
        }
    }

    // ---------- platform helpers (targetSdk 36) ----------
    void requestNotificationPermission() {
        if (Build.VERSION.SDK_INT >= 33
                && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                        != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(
                    new String[]{Manifest.permission.POST_NOTIFICATIONS}, 1001);
        }
    }

    // Edge-to-edge (enforced from targetSdk 35): pad the root view by the
    // status/navigation bar insets so content is never hidden under them.
    // Light mode needs dark status/navigation icons; edge-to-edge
    // (targetSdk 35+) ignores setStatusBarColor, so set appearance.
    void applySystemBarAppearance() {
      try {
        if (Build.VERSION.SDK_INT < 35) {
            getWindow().setStatusBarColor(SURFACE);
            getWindow().setNavigationBarColor(BG);
        }
        if (Build.VERSION.SDK_INT >= 30) {
            android.view.WindowInsetsController c = getWindow().getInsetsController();
            if (c != null) {
                int mask = android.view.WindowInsetsController.APPEARANCE_LIGHT_STATUS_BARS
                        | android.view.WindowInsetsController.APPEARANCE_LIGHT_NAVIGATION_BARS;
                c.setSystemBarsAppearance(nightMode ? 0 : mask, mask);
            }
        } else {
            int flags = getWindow().getDecorView().getSystemUiVisibility();
            if (!nightMode) {
                flags |= View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR;
                if (Build.VERSION.SDK_INT >= 27) flags |= View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR;
            } else {
                flags &= ~View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR;
                if (Build.VERSION.SDK_INT >= 27) flags &= ~View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR;
            }
            getWindow().getDecorView().setSystemUiVisibility(flags);
        }
      } catch (Exception ignored) { /* never block startup for bar styling */ }
    }

    void applyBarInsets(final View root, final int baseL, final int baseT,
                        final int baseR, final int baseB) {
        root.setOnApplyWindowInsetsListener(new View.OnApplyWindowInsetsListener() {
            public WindowInsets onApplyWindowInsets(View v, WindowInsets insets) {
                int left, top, right, bottom;
                if (Build.VERSION.SDK_INT >= 30) {
                    android.graphics.Insets bars = insets.getInsets(
                            WindowInsets.Type.systemBars()
                                    | WindowInsets.Type.displayCutout());
                    left = bars.left; top = bars.top;
                    right = bars.right; bottom = bars.bottom;
                } else {
                    left = insets.getSystemWindowInsetLeft();
                    top = insets.getSystemWindowInsetTop();
                    right = insets.getSystemWindowInsetRight();
                    bottom = insets.getSystemWindowInsetBottom();
                }
                v.setPadding(baseL + left, baseT + top, baseR + right, baseB + bottom);
                return insets;
            }
        });
        root.requestApplyInsets();
    }

    // Menu entry: set a PIN, change it, or remove app lock.
    void appLockDialog() {
        if (!pinSet()) {
            new TrackedBuilder(this)
                    .setTitle(t("অ্যাপ লক: বন্ধ আছে", "App lock: off"))
                    .setMessage(t("চালু করলে অ্যাপ খুলতে প্রথমে ফিঙ্গারপ্রিন্ট চাইবে, ", "When turned on, opening the app will ask for your fingerprint first, ")
                            + t("ফিঙ্গারপ্রিন্ট না মিললে বা না থাকলে PIN দিয়ে আনলক করা যাবে। ", "if the fingerprint does not match or is not available, you can unlock with your PIN. ")
                            + t("PIN সেট করলেই লক চালু হবে।", "The lock turns on as soon as you set a PIN."))
                    .setPositiveButton(t("লক চালু করুন", "Turn on lock"), new DialogInterface.OnClickListener() {
                        public void onClick(DialogInterface di, int w) { setPinDialog(null); }
                    })
                    .setNegativeButton(t("বাতিল", "Cancel"), null).show();
            return;
        }
        new TrackedBuilder(this)
                .setTitle(t("অ্যাপ লক: চালু আছে", "App lock: on"))
                .setMessage(t("অ্যাপ খুলতে প্রথমে ফিঙ্গারপ্রিন্ট চাইবে, অথবা PIN দিয়ে আনলক করা যাবে।", "Opening the app will ask for your fingerprint first, or you can unlock with your PIN."))
                .setPositiveButton(t("লক বন্ধ করুন", "Turn off lock"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) { verifyThenPinRemove(); }
                })
                .setNeutralButton(t("PIN পরিবর্তন", "Change PIN"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) { verifyThenPinChange(); }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
    }

    void verifyThenPinChange() {
        LinearLayout box = dialogBox();
        final EditText cur = field(t("বর্তমান PIN", "Current PIN"), false);
        cur.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        box.addView(pinRow(cur, -2));
        new TrackedBuilder(this).setTitle(t("বর্তমান PIN দিন", "Enter your current PIN")).setView(box)
                .setPositiveButton(t("পরবর্তী", "Next"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) {
                        final String v = cur.getText().toString().trim();
                        if (v.isEmpty()) toast(t("একটি পিন দিন", "Enter a PIN"));
                        else checkPinAsync(v, new PinCallback() {
                            public void result(boolean ok) {
                                if (ok) setPinDialog(null);
                                else toast(t("ভুল PIN", "Wrong PIN"));
                            }
                        });
                    }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
    }

    void verifyThenPinRemove() {
        LinearLayout box = dialogBox();
        final EditText cur = field(t("বর্তমান PIN", "Current PIN"), false);
        cur.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        box.addView(pinRow(cur, -2));
        new TrackedBuilder(this).setTitle(t("লক বন্ধ করতে PIN দিন", "Enter PIN to turn off the lock")).setView(box)
                .setPositiveButton(t("বন্ধ করুন", "Turn off"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) {
                        final String v = cur.getText().toString().trim();
                        if (v.isEmpty()) { toast(t("একটি পিন দিন", "Enter a PIN")); return; }
                        checkPinAsync(v, new PinCallback() {
                            public void result(boolean ok) {
                                if (ok) {
                                    clearPin();
                                    toast(t("অ্যাপ লক বন্ধ করা হয়েছে", "App lock turned off"));
                                } else toast(t("ভুল PIN", "Wrong PIN"));
                            }
                        });
                    }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
    }

    void setPinDialog(String ignored) {
        LinearLayout box = dialogBox();
        final EditText p1 = field(t("নতুন PIN (৪-৬ সংখ্যা)", "New PIN (4-6 digits)"), false);
        p1.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        final EditText p2 = field(t("আবার লিখুন", "Type it again"), false);
        p2.setInputType(InputType.TYPE_CLASS_NUMBER | InputType.TYPE_NUMBER_VARIATION_PASSWORD);
        box.addView(pinRow(p1, -2));
        box.addView(pinRow(p2, -2), lpTop(-1, -2, 0, 8));
        // Keep the dialog open on any mistake: AlertDialog buttons dismiss
        // by themselves, so the Save handler is replaced after show().
        // Valid first PIN + empty retype moves focus to the retype field
        // with a toast; only a matching pair saves and closes.
        final AlertDialog dlg = new TrackedBuilder(this).setTitle(t("অ্যাপ লকের PIN সেট করুন", "Set the app lock PIN")).setView(box)
                .setPositiveButton(t("সংরক্ষণ", "Save"), null)
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
        dlg.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                String a = p1.getText().toString().trim();
                String b = p2.getText().toString().trim();
                if (a.length() < 4 || a.length() > 6) {
                    toast(t("PIN ৪ থেকে ৬ সংখ্যার হতে হবে", "PIN must be 4 to 6 digits"));
                    p1.requestFocus();
                    return;
                }
                if (b.isEmpty()) {
                    toast(t("আবার PIN লিখুন", "Type the PIN again"));
                    p2.requestFocus();
                    android.view.inputmethod.InputMethodManager imm =
                            (android.view.inputmethod.InputMethodManager)
                                    getSystemService(Context.INPUT_METHOD_SERVICE);
                    if (imm != null) imm.showSoftInput(p2,
                            android.view.inputmethod.InputMethodManager.SHOW_IMPLICIT);
                    return;
                }
                if (!a.equals(b)) {
                    toast(t("দুটো PIN মেলেনি, আবার লিখুন", "The two PINs do not match, type it again"));
                    p2.setText("");
                    p2.requestFocus();
                    return;
                }
                sessionUnlocked = true;
                dismissSafe(dlg);
                setPinAsync(a, new Runnable() {
                    public void run() { toast(t("অ্যাপ লক চালু হয়েছে", "App lock turned on")); }
                });
            }
        });
    }

    void showMenu(View anchor) {
        final Dialog dlg = new Dialog(this);
        trackDialog(dlg);
        dlg.requestWindowFeature(Window.FEATURE_NO_TITLE);
        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setBackgroundColor(SURFACE);
        panel.setPadding(0, dp(18), 0, dp(12));
        TextView title = text("Lab Control", 17, INK, true);
        title.setPadding(dp(20), 0, dp(20), dp(10));
        panel.addView(title, lp(-1, -2, 0));
        View hairline = new View(this);
        hairline.setBackgroundColor(LINE);
        LinearLayout.LayoutParams hp = lp(-1, Math.max(1, dp(1)), 0);
        hp.bottomMargin = dp(6);
        panel.addView(hairline, hp);
        String[] labels = {t("ম্যানুয়ালি পিসি যোগ করুন", "Add a PC manually"), t("মাস্টার পাসওয়ার্ড", "Master password"), t("সময়সূচি", "Schedule"),
                t("কার্যের ইতিহাস", "Action history"), t("সেটআপ নির্দেশিকা", "Setup guide"), t("পিসি সেটআপ ফাইল", "PC setup file"),
                t("অ্যাপ লক", "App lock"), t("পিসি আপডেট", "PC update"),
                t("ভাষা / Language", "ভাষা / Language")};
        int[] icons = {R.drawable.ic_plus, R.drawable.ic_key, R.drawable.ic_clock,
                R.drawable.ic_history, R.drawable.ic_guide, R.drawable.ic_download,
                R.drawable.ic_lock, R.drawable.ic_update, R.drawable.ic_language};
        for (int i = 0; i < labels.length; i++) {
            final int id = i + 1;
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL | Gravity.START);
            row.setPadding(dp(20), 0, dp(16), 0);
            row.setBackground(ripple(new ColorDrawable(Color.TRANSPARENT)));
            ImageView iv = new ImageView(this);
            iv.setImageDrawable(icon(icons[i], ACCENT, 22));
            row.addView(iv, lp(dp(22), dp(22), 0));
            TextView label = text(labels[i], 15, INK, false);
            LinearLayout.LayoutParams llp = lp(-2, -2, 0);
            llp.leftMargin = dp(12);
            row.addView(label, llp);
            if (id == 8) {
                int upd = updateAvailableCount();
                if (upd > 0) {
                    TextView badge = text(String.valueOf(upd), 11, Color.WHITE, true);
                    badge.setGravity(Gravity.CENTER);
                    badge.setPadding(dp(7), dp(1), dp(7), dp(1));
                    badge.setBackground(rounded(0xFFE53935, 10));
                    LinearLayout.LayoutParams bpp = lp(-2, -2, 0);
                    bpp.leftMargin = dp(10);
                    row.addView(badge, bpp);
                }
            }
            row.setOnClickListener(new View.OnClickListener() {
                public void onClick(View v) {
                    // menu stays open; the chosen item opens above it
                    if (id == 1) manualAddDialog();
                    else if (id == 2) tokenDialog();
                    else if (id == 3) scheduleDialog();
                    else if (id == 4) showHistory();
                    else if (id == 5) setupGuideDialog();
                    else if (id == 6) pcSetupDialog();
                    else if (id == 7) appLockDialog();
                    else if (id == 8) pcUpdateDialog();
                    else languageDialog();
                }
            });
            panel.addView(row, lp(-1, dp(52), 0));
        }
        View footLine = new View(this);
        footLine.setBackgroundColor(LINE);
        LinearLayout.LayoutParams fp = lp(-1, Math.max(1, dp(1)), 0);
        fp.topMargin = dp(8);
        panel.addView(footLine, fp);
        TextView footer = text("Lab Control  " + appVersion()
                + t("\nডেভেলপার: Rahmatullah Borhan", "\nDeveloper: Rahmatullah Borhan"),
                12, MUTED, false);
        footer.setPadding(dp(20), dp(10), dp(20), dp(4));
        footer.setLineSpacing(0, 1.25f);
        panel.addView(footer, lp(-1, -2, 0));
        ScrollView menuScroll = new ScrollView(this);
        menuScroll.setBackgroundColor(SURFACE);
        menuScroll.addView(panel, new ViewGroup.LayoutParams(-1, -2));
        dlg.setContentView(menuScroll);
        dlg.setCanceledOnTouchOutside(true);
        Window w = dlg.getWindow();
        if (w != null) {
            int screenW = getResources().getDisplayMetrics().widthPixels;
            int drawerW = Math.min((int) (screenW * 0.72f), dp(320));
            w.setLayout(drawerW, ViewGroup.LayoutParams.MATCH_PARENT);
            w.setGravity(Gravity.START | Gravity.TOP);
            w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            w.setDimAmount(0.35f);
            menuScroll.setTranslationX(-drawerW);
            menuScroll.animate().translationX(0).setDuration(220).start();
        }
        dlg.show();
    }

    String appVersion() {
        try {
            return "v" + getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
        } catch (Exception e) {
            return "";
        }
    }

    // The PC setup app is hosted in the GitHub repo (base64 text);
    // download, decode and save it to Downloads.
    void downloadPcSetup() {
        toast(t("পিসি সেটআপ ফাইল ডাউনলোড হচ্ছে...", "Downloading the PC setup file..."));
        pool.execute(new Runnable() {
            public void run() {
                try {
                    byte[] raw = downloadBytes(
                            "https://raw.githubusercontent.com/QICF23/Lab-Control/main/LabControlSetup.exe",
                            4L * 1024 * 1024);
                    byte[] exe = raw;
                    // repo copy is base64 text; decode if it is not an exe yet
                    if (exe.length < 2 || exe[0] != 'M' || exe[1] != 'Z') {
                        exe = Base64.decode(new String(exe, "UTF-8").trim(), Base64.DEFAULT);
                    }
                    if (exe.length < 2 || exe[0] != 'M' || exe[1] != 'Z')
                        throw new Exception("not an exe");
                    // Verify the RSA signature before saving an executable.
                    String sig = new String(downloadBytes(
                            "https://raw.githubusercontent.com/QICF23/Lab-Control/main/LabControlSetup.exe.sig",
                            8192), "UTF-8").replaceAll("\\s+", "");
                    if (!verifySetupSignature(exe, sig))
                        throw new Exception("signature");
                    saveToDownloads("LabControlSetup.exe", exe);
                    toast(t("ডাউনলোড হয়েছে: Downloads/LabControlSetup.exe", "Downloaded: Downloads/LabControlSetup.exe"));
                } catch (Exception e) {
                    toast(t("ডাউনলোড হয়নি, ইন্টারনেট সংযোগ দেখে আবার চেষ্টা করুন", "Download failed; check your internet connection and try again"));
                }
            }
        });
    }

    boolean verifySetupSignature(byte[] data, String sigBase64) {
        try {
            byte[] modulus = Base64.decode(
                    "2sNWGOlRJyR28pUrcwBYcNQEVLtvdhgwKFZ53plGfIZYMNh9fg3/gkM5lK+yZ95rP+IaIhm9ED1X458bfOM9b8myd3FzuG4avvkBNywN87/lG+ekiget4ojqxxdE8oZubiaH7AJO/gXBtnJpXn4h2VSz/N/ZPGa9YT4fa+tcQJtsJAv9bgIyeJhKsnP2Gj1JWOXjFKAeBSXfBLM3uIEJCz/XCqXMA7tK+xo8b+m4uWId6eB8FrGnEdBXYcqqXmMO3rLN2cMNFeDAFnYWOAtNSUYzL0FeEc3Pn/yEAgfkK6GHCCZw4Z3UrhB5rvsMS/ZZpAWsKITEmUmOHsgPf+hDlQ==",
                    Base64.DEFAULT);
            java.math.BigInteger mod = new java.math.BigInteger(1, modulus);
            java.math.BigInteger exp = new java.math.BigInteger(1,
                    Base64.decode("AQAB", Base64.DEFAULT));
            java.security.PublicKey key = java.security.KeyFactory
                    .getInstance("RSA").generatePublic(
                            new java.security.spec.RSAPublicKeySpec(mod, exp));
            java.security.Signature v = java.security.Signature
                    .getInstance("SHA256withRSA");
            v.initVerify(key);
            v.update(data);
            return v.verify(Base64.decode(sigBase64, Base64.DEFAULT));
        } catch (Exception e) { return false; }
    }

    // A file name can come from the PC (file download), so it is never
    // trusted as a path: sanitizeFileName strips any directory part,
    // and on the legacy file path the canonical target must sit
    // directly inside Downloads. Nothing is written outside Downloads.
    java.io.File downloadsFile(String name) throws Exception {
        java.io.File dir = android.os.Environment.getExternalStoragePublicDirectory(
                android.os.Environment.DIRECTORY_DOWNLOADS);
        if (!dir.exists()) dir.mkdirs();
        java.io.File f = new java.io.File(dir, sanitizeFileName(name));
        String dirPath = dir.getCanonicalPath();
        if (!f.getCanonicalPath().startsWith(dirPath + java.io.File.separator))
            throw new Exception(t("Downloads ফোল্ডারে রাখা যায়নি",
                    "Could not save to Downloads"));
        return f;
    }

    void saveToDownloads(String name, byte[] data) throws Exception {
        name = sanitizeFileName(name);
        if (android.os.Build.VERSION.SDK_INT >= 29) {
            android.content.ContentValues v = new android.content.ContentValues();
            v.put(android.provider.MediaStore.Downloads.DISPLAY_NAME, name);
            v.put(android.provider.MediaStore.Downloads.MIME_TYPE, "application/octet-stream");
            android.net.Uri uri = getContentResolver().insert(
                    android.provider.MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
            lastDownloadsUri = uri;
            lastDownloadsFile = null;
            if (uri == null) throw new Exception(
                    t("Downloads ফোল্ডারে রাখা যায়নি", "Could not save to Downloads"));
            try {
                java.io.OutputStream out = getContentResolver().openOutputStream(uri);
                if (out == null) throw new Exception(
                        t("Downloads ফোল্ডারে রাখা যায়নি", "Could not save to Downloads"));
                out.write(data);
                out.close();
            } catch (Exception e) {
                // Do not leave an empty row behind in Downloads.
                try { getContentResolver().delete(uri, null, null); }
                catch (Exception ignored) {}
                throw e;
            }
        } else {
            java.io.FileOutputStream out =
                    new java.io.FileOutputStream(downloadsFile(name));
            out.write(data);
            out.close();
        }
    }

    static final String SETUP_PAGE = "https://qicf23.github.io/Lab-Control/setup/";

    void pcSetupDialog() {
        LinearLayout box = dialogBox();
        TextView msg = text(t("পিসিতে agent বসানোর LabControlSetup.exe ফাইলটি ফোনে ডাউনলোড করে পিসিতে নিতে পারেন, ", "You can download LabControlSetup.exe for installing the agent on the PC to your phone and take it to the PC, ")
                + t("অথবা লিংকটি কপি/শেয়ার করে সরাসরি পিসিতে পাঠাতে পারেন।", "or copy/share the link to send it straight to the PC."), 14, INK, false);
        msg.setLineSpacing(0, 1.3f);
        box.addView(msg);
        TextView link = text(SETUP_PAGE, 14, ACCENT, false);
        box.addView(link, lpTop(-1, -2, 0, 12));
        final AlertDialog dlg = new TrackedBuilder(this)
                .setTitle(t("পিসি সেটআপ ফাইল", "PC setup file"))
                .setView(box)
                .create();
        // Same three-button row style as the setup guide dialog.
        LinearLayout btnRow = new LinearLayout(this);
        btnRow.setOrientation(LinearLayout.HORIZONTAL);
        String copyLabel = t("লিংক কপি", "Copy link");
        String shareLabel = t("শেয়ার", "Share");
        String dlLabel = t("ডাউনলোড", "Download");
        Button copy = neutralButton(copyLabel, 0);
        Button share = neutralButton(shareLabel, 0);
        Button dl = filledButton(dlLabel, 0);
        Button[] btns = {copy, share, dl};
        for (Button b : btns) {
            b.setTextSize(12);
            b.setSingleLine(true);
            b.setPadding(dp(4), 0, dp(4), 0);
        }
        copy.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                copyToClipboard(t("সেটআপ লিংক", "Setup link"), SETUP_PAGE);
                dismissSafe(dlg);
            }
        });
        share.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                Intent send = new Intent(Intent.ACTION_SEND);
                send.setType("text/plain");
                send.putExtra(Intent.EXTRA_TEXT,
                        t("Lab Control পিসি সেটআপ: ", "Lab Control PC setup: ") + SETUP_PAGE);
                startActivity(Intent.createChooser(send, t("সেটআপ লিংক পাঠান", "Send setup link")));
                dismissSafe(dlg);
            }
        });
        dl.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { downloadPcSetup(); dismissSafe(dlg); }
        });
        btnRow.addView(copy, lp(0, ROW, 100));
        LinearLayout.LayoutParams bp1 = lp(0, ROW, 80);
        bp1.leftMargin = dp(6);
        btnRow.addView(share, bp1);
        LinearLayout.LayoutParams bp2 = lp(0, ROW, 110);
        bp2.leftMargin = dp(6);
        btnRow.addView(dl, bp2);
        LinearLayout.LayoutParams brp = lpTop(-1, -2, 0, 16);
        brp.bottomMargin = dp(4);
        box.setPadding(dp(20), dp(6), dp(20), dp(18));
        box.addView(btnRow, brp);
        dlg.show();
        trackDialog(dlg);
        fitButtonRow(btns, new String[]{copyLabel, shareLabel, dlLabel}, 12f);
    }

    // ---------- schedule (1): daily auto power-on/unlock and shutdown ----------
    void scheduleDialog() {
        LinearLayout box = dialogBox();
        if (android.os.Build.VERSION.SDK_INT >= 31) {
            android.app.AlarmManager am =
                    (android.app.AlarmManager) getSystemService(ALARM_SERVICE);
            if (am != null && !am.canScheduleExactAlarms()) {
                TextView warn = text(t("সতর্কতা: Alarms অনুমতি দেওয়া নেই, তাই সময়সূচি ঠিক সময়ে নাও চলতে পারে। সময়সূচি চালু করলে অনুমতি চাওয়া হবে।", "Warning: the Alarms permission is not granted, so the schedule may not run on time. Permission will be asked when you turn a schedule on."),
                        12, 0xFFB3261E, false);
                box.addView(warn, lpTop(-1, -2, 0, 0));
            }
        }
        box.addView(scheduleBlock(t("সব চালু ও আনলক", "Turn on & unlock all"), "sched_on", 8, 0), lpTop(-1, -2, 0, 10));
        box.addView(scheduleBlock(t("সব বন্ধ", "Shut down all"), "sched_off", 17, 0), lpTop(-1, -2, 0, 10));
        box.addView(text(t("প্রতিদিন নির্দিষ্ট সময়ে এই Wi-Fi-র পিসিগুলোতে কাজ হবে। ", "Every day at the set time, the action will run on this Wi-Fi's PCs. ")
                + t("ফোনে অ্যাপ বন্ধ থাকলেও চলবে, তবে ফোন ও পিসি একই Wi-Fi-তে থাকতে হবে। ", "It works even if the app is closed on the phone, but the phone and PCs must be on the same Wi-Fi. ")
                + t("Android-এর কারণে কয়েক মিনিট এদিক-ওদিক হতে পারে।", "Android may shift it by a few minutes."),
                12, MUTED, false), lpTop(-1, -2, 0, 12));
        new TrackedBuilder(this)
                .setTitle(t("সময়সূচি", "Schedule"))
                .setView(box)
                .setPositiveButton(t("ঠিক আছে", "OK"), null).show();
    }

    View scheduleBlock(final String label, final String key, int defH, int defM) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(10), dp(10), dp(10), dp(12));
        card.setBackground(rounded(NEUTRAL_SOFT, 12));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout info = new LinearLayout(this);
        info.setOrientation(LinearLayout.VERTICAL);
        TextView labelView = text(label, 14, INK, true);
        labelView.setSingleLine(true);
        info.addView(labelView);
        final boolean enabled = prefs.getBoolean(key + "_enabled", false);
        final TextView state = text(enabled ? t("চালু আছে", "On") : t("বন্ধ আছে", "Off"),
                12, enabled ? ACCENT : MUTED, false);
        info.addView(state);
        row.addView(info, lp(0, -2, 1));

        android.widget.Switch sw = new android.widget.Switch(this);
        sw.setChecked(enabled);
        sw.setShowText(false);
        LinearLayout.LayoutParams swp = lp(-2, -2, 0);
        swp.leftMargin = dp(6);
        row.addView(sw, swp);
        card.addView(row);

        // direct time input on its own row: hour : minute with AM/PM toggle,
        // so the label above always stays on one line
        LinearLayout timeRow = new LinearLayout(this);
        timeRow.setOrientation(LinearLayout.HORIZONTAL);
        timeRow.setGravity(Gravity.CENTER_VERTICAL);
        int storedH = prefs.getInt(key + "_hour", defH);
        final boolean[] pm = {storedH >= 12};
        int hour12 = storedH % 12;
        if (hour12 == 0) hour12 = 12;
        final EditText hourF = field(t("ঘণ্টা", "Hour"), false);
        hourF.setInputType(InputType.TYPE_CLASS_NUMBER);
        hourF.setGravity(Gravity.CENTER);
        hourF.setPadding(dp(4), dp(8), dp(4), dp(8));
        hourF.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(2)});
        hourF.setText(String.format(Locale.US, "%02d", hour12));
        final EditText minF = field(t("মিনিট", "Minute"), false);
        minF.setInputType(InputType.TYPE_CLASS_NUMBER);
        minF.setGravity(Gravity.CENTER);
        minF.setPadding(dp(4), dp(8), dp(4), dp(8));
        minF.setFilters(new android.text.InputFilter[]{new android.text.InputFilter.LengthFilter(2)});
        minF.setText(String.format(Locale.US, "%02d", prefs.getInt(key + "_min", defM)));
        timeRow.addView(text(t("সময়", "Time"), 13, MUTED, false), lp(0, -2, 1));
        timeRow.addView(hourF, lp(dp(48), ROW, 0));
        TextView colon = text(":", 16, INK, true);
        colon.setPadding(dp(3), 0, dp(3), 0);
        timeRow.addView(colon, lp(-2, -2, 0));
        timeRow.addView(minF, lp(dp(48), ROW, 0));
        final TextView ampm = text(pm[0] ? "PM" : "AM", 13, ACCENT, true);
        ampm.setGravity(Gravity.CENTER);
        ampm.setPadding(dp(6), dp(8), dp(6), dp(8));
        ampm.setBackground(ripple(rounded(SURFACE, 10)));
        LinearLayout.LayoutParams amp = lp(dp(46), ROW, 0);
        amp.leftMargin = dp(6);
        timeRow.addView(ampm, amp);
        card.addView(timeRow, lpTop(-1, -2, 0, 8));

        final boolean[] timeValid = {true};
        Runnable saveTime = new Runnable() {
            public void run() { saveTimeQuiet(false); }
            void saveTimeQuiet(boolean quiet) {
                try {
                    int hh12 = Integer.parseInt(hourF.getText().toString().trim());
                    int mm = Integer.parseInt(minF.getText().toString().trim());
                    if (hh12 < 1 || hh12 > 12 || mm < 0 || mm > 59) {
                        timeValid[0] = false;
                        if (!quiet) toast(t("সঠিক সময় দিন (ঘণ্টা ১-১২, মিনিট ০-৫৯)", "Enter a valid time (hour 1-12, minute 0-59)"));
                        return;
                    }
                    timeValid[0] = true;
                    int hh = hh12 % 12 + (pm[0] ? 12 : 0);
                    prefs.edit().putInt(key + "_hour", hh).putInt(key + "_min", mm).apply();
                    ScheduleReceiver.arm(MainActivity.this);
                } catch (Exception e) {
                    timeValid[0] = false;
                    if (!quiet) toast(t("সঠিক সময় দিন (ঘণ্টা ১-১২, মিনিট ০-৫৯)", "Enter a valid time (hour 1-12, minute 0-59)"));
                }
            }
        };
        android.text.TextWatcher watcher = new android.text.TextWatcher() {
            public void beforeTextChanged(CharSequence c, int a, int b, int d) {}
            public void onTextChanged(CharSequence c, int a, int b, int d) {}
            public void afterTextChanged(android.text.Editable e) {
                if (hourF.getText().length() == 2 && minF.getText().length() == 2) saveTime.run();
            }
        };
        hourF.addTextChangedListener(watcher);
        minF.addTextChangedListener(watcher);
        ampm.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                pm[0] = !pm[0];
                ampm.setText(pm[0] ? "PM" : "AM");
                saveTime.run();
            }
        });
        sw.setOnCheckedChangeListener(new android.widget.CompoundButton.OnCheckedChangeListener() {
            public void onCheckedChanged(android.widget.CompoundButton b, boolean now) {
                saveTime.run();
                if (now && !timeValid[0]) {
                    b.setChecked(false);
                    state.setText(t("বন্ধ আছে", "Off"));
                    state.setTextColor(MUTED);
                    return;
                }
                prefs.edit().putBoolean(key + "_enabled", now).apply();
                ScheduleReceiver.arm(MainActivity.this);
                if (now) ensureExactAlarmPermission();
                state.setText(now ? t("চালু আছে", "On") : t("বন্ধ আছে", "Off"));
                state.setTextColor(now ? ACCENT : MUTED);
            }
        });

        // day chips inside the same gray card, Saturday first
        LinearLayout days = new LinearLayout(this);
        days.setOrientation(LinearLayout.HORIZONTAL);
        days.setGravity(Gravity.CENTER);
        final int[] order = {7, 1, 2, 3, 4, 5, 6};
        final String[] dayNames = {t("শনি", "Sat"), t("রবি", "Sun"), t("সোম", "Mon"), t("মঙ্গল", "Tue"), t("বুধ", "Wed"), t("বৃহ", "Thu"), t("শুক্র", "Fri")};
        for (int i = 0; i < 7; i++) {
            final int day = order[i];
            final TextView chip = text(dayNames[i], 12, INK, false);
            chip.setGravity(Gravity.CENTER);
            chip.setPadding(dp(2), dp(6), dp(2), dp(6));
            styleDayChip(chip, scheduleDayEnabled(key, day));
            chip.setOnClickListener(new View.OnClickListener() {
                public void onClick(View v) {
                    boolean now = !scheduleDayEnabled(key, day);
                    setScheduleDay(key, day, now);
                    styleDayChip(chip, now);
                    ScheduleReceiver.arm(MainActivity.this);
                }
            });
            LinearLayout.LayoutParams cp = lp(0, -2, 1);
            if (i > 0) cp.leftMargin = dp(5);
            days.addView(chip, cp);
        }
        card.addView(days, lpTop(-1, -2, 0, 10));
        return card;
    }

    void styleDayChip(TextView chip, boolean on) {
        chip.setTextColor(on ? Color.WHITE : MUTED);
        chip.setBackground(ripple(rounded(on ? ACCENT : SURFACE, 10)));
    }

    boolean scheduleDayEnabled(String key, int day) {
        String days = prefs.getString(key + "_days", "1,2,3,4,5,6,7");
        for (String part : days.split(",")) if (part.trim().equals(String.valueOf(day))) return true;
        return false;
    }

    void setScheduleDay(String key, int day, boolean on) {
        StringBuilder sb = new StringBuilder();
        for (int d = 1; d <= 7; d++) {
            boolean enabled = d == day ? on : scheduleDayEnabled(key, d);
            if (enabled) {
                if (sb.length() > 0) sb.append(",");
                sb.append(d);
            }
        }
        prefs.edit().putString(key + "_days", sb.toString()).apply();
    }

    void ensureExactAlarmPermission() {
        if (android.os.Build.VERSION.SDK_INT < 31) return;
        android.app.AlarmManager am =
                (android.app.AlarmManager) getSystemService(ALARM_SERVICE);
        if (am != null && !am.canScheduleExactAlarms()) {
            toast(t("ঠিক সময়ে কাজের জন্য Alarms অনুমতি দিন", "Allow the Alarms permission so it runs on time"));
            try {
                Intent i = new Intent(android.provider.Settings.ACTION_REQUEST_SCHEDULE_EXACT_ALARM,
                        android.net.Uri.parse("package:" + getPackageName()));
                startActivity(i);
            } catch (Exception ignored) {}
        }
    }

    void setupGuideDialog() {
        LinearLayout box = dialogBox();
        android.widget.ScrollView scroll = new android.widget.ScrollView(this);
        TextView body = text(
            t("Lab Control দিয়ে ফোন থেকে ল্যাবের সব পিসি অন, আনলক, লক ও বন্ধ করা যায়।\n\n", "With Lab Control you can turn on, unlock, lock and shut down all the lab PCs from your phone.\n\n")
            + t("যা যা লাগবে\n", "What you need\n")
            + t("• প্রতিটি পিসিতে Lab Control agent (একবার সেটআপ)\n", "• The Lab Control agent on each PC (one-time setup)\n")
            + t("• ফোন ও পিসি একই Wi-Fi / নেটওয়ার্কে\n", "• Phone and PCs on the same Wi-Fi / network\n")
            + t("• পিসি অন করতে LAN কেবল লাগানো থাকা ভালো\n\n", "• A LAN cable should be connected to turn a PC on\n\n")
            + t("ধাপ ১: পিসিতে সেটআপ (প্রতিটি পিসিতে একবার)\n", "Step 1: Set up the PC (once on each PC)\n")
            + t("মেনু থেকে \"পিসি সেটআপ ফাইল\" ডাউনলোড করে LabControlSetup.exe ফাইলটি পিসিতে নিন। ", "From the menu, download the \"PC setup file\" and take LabControlSetup.exe to the PC. ")
            + t("LabControlSetup.exe চালান। নীল সতর্কবার্তা (Windows protected your PC) এলে প্রথমে More info চাপুন, তারপর Run anyway বোতাম আসবে, সেটা চাপুন। এরপর Windows অনুমতি চাইলে Yes দিন। ", "Run LabControlSetup.exe. If the blue warning (Windows protected your PC) appears, first tap More info, then a Run anyway button will appear - tap that. Then choose Yes if Windows asks for permission. ")
            + t("নিজের পছন্দের Master password লিখুন (সব পিসি ও ফোনে একই), তারপর ওই পিসির সাইন-ইন PIN বা পাসওয়ার্ড দিয়ে Install চাপুন, ", "Type your own Master password (the same on every PC and the phone), then that PC's sign-in PIN or password and press Install, ")
            + t("লক স্ক্রিনে যেটা চায় ঠিক সেটাই। এই সেটআপ প্রতিটি পিসিতে একবারই করতে হবে; এরপরের সব আপডেট অ্যাপ থেকেই যাবে, exe আর চালাতে হবে না।\n\n", "exactly what the lock screen asks for. This setup is done only once on each PC; every later update comes from the app, so you never need to run the exe again.\n\n")
            + t("ধাপ ২: ফোনে Master password\n", "Step 2: Master password on the phone\n")
            + t("অ্যাপের মেনু থেকে মাস্টার পাসওয়ার্ডে গিয়ে একই password লিখুন।\n\n", "Go to Master password in the app menu and type the same password.\n\n")
            + t("ধাপ ৩: পিসি খোঁজা\n", "Step 3: Find the PCs\n")
            + t("ফোন ল্যাবের Wi-Fi-তে যুক্ত করে \"নেটওয়ার্কে পিসি খুঁজুন\" চাপুন। ", "Join the lab Wi-Fi on your phone and tap \"Find PCs on the network\". ")
            + t("চালু পিসিগুলো নাম, IP ও MACসহ তালিকায় আসবে। ", "PCs that are on will appear in the list with their name, IP and MAC. ")
            + t("যে Wi-Fi-তে থাকবেন, শুধু সেই Wi-Fi-র পিসিই দেখাবে।\n\n", "Only the PCs of the Wi-Fi you are on will be shown.\n\n")
            + t("ধাপ ৪: ব্যবহার\n", "Step 4: Use\n")
            + t("\"সব চালু ও আনলক\" চাপলে বন্ধ পিসি অন হয়ে আনলক হবে, কয়েক মিনিট লাগতে পারে। ", "Tap \"Turn on & unlock all\" and PCs that are off will turn on and unlock; it may take a few minutes. ")
            + t("একটি পিসির কার্ড থেকেও আলাদা করে অন, আনলক, লক, স্লিপ, রিস্টার্ট, বন্ধ করা যায়। ", "From a PC's card you can also turn it on, unlock, lock, sleep, restart or shut it down individually. ")
            + t("পিসির কার্ডে লম্বা চাপ দিলে একসঙ্গে অনেক পিসি নির্বাচন করে কাজ করা, গ্রুপের নাম দেওয়া বা মুছে ফেলা যায়।\n\n", "Long-press a PC's card to select several PCs at once and act on them, set a group name, or remove them.\n\n")
            + t("পিসি অন না হলে\n", "If a PC does not turn on\n")
            + t("• LAN কেবল ও বিদ্যুৎ সংযোগ আছে কি না দেখুন\n", "• Check the LAN cable and power connection\n")
            + t("• পিসিতে LabControlSetup.exe আবার administrator হিসেবে চালান (Wake-on-LAN সেটিং ইনস্টলের সময়ই চালু হয়)\n", "• Run LabControlSetup.exe again on the PC as administrator (Wake-on-LAN settings are turned on during install)\n")
            + t("• তবু না হলে BIOS সেটআপে Wake on LAN / Power On by PCI-E চালু করুন\n", "• If it still does not work, turn on Wake on LAN / Power On by PCI-E in the BIOS setup\n")
            + t("• Wi-Fi দিয়ে বন্ধ পিসি জাগানো বেশিরভাগ ক্ষেত্রে কাজ করে না\n\n", "• Waking a PC that is off over Wi-Fi usually does not work\n\n")
            + t("সমস্যা হলে\n", "If something goes wrong\n")
            + t("• পিসি পাওয়া যাচ্ছে না: পিসি চালু ও একই Wi-Fi-তে আছে কি না, agent চলছে কি না দেখুন\n", "• PC not found: check the PC is on, on the same Wi-Fi, and the agent is running\n")
            + t("• Password ভুল দেখালে: ফোন ও পিসিতে একই Master password লেখা হয়েছে কি না মিলিয়ে নিন\n", "• If it says the password is wrong: check the same Master password was typed on the phone and the PC\n")
            + t("• আনলক না হলে: পিসির PIN/পাসওয়ার্ড বদলে থাকলে পিসিতে LabControlSetup.exe খুলে Save changes দিয়ে হালনাগাদ করুন\n", "• If it does not unlock: if the PC's PIN/password has changed, open LabControlSetup.exe on the PC and use Save changes to update it\n")
            + t("• পিসির IP বদলে গেলে আবার \"নেটওয়ার্কে পিসি খুঁজুন\" চাপুন, রাউটারে DHCP reservation করে রাখলে IP বদলাবে না\n\n", "• If a PC's IP changes, tap \"Find PCs on the network\" again; a DHCP reservation on the router keeps the IP fixed\n\n")
            + t("নিরাপত্তা\n", "Security\n")
            + t("Master password কারও সঙ্গে শেয়ার করবেন না। অ্যাপটি শুধু নিজের নেটওয়ার্কে কাজ করে, ", "Do not share the Master password with anyone. The app works only on your own network; ")
            + t("রাউটারে port forwarding করবেন না। অ্যাপ লক চালু করে রাখলে অন্য কেউ ফোন হাতে পেলেও পিসি নিয়ন্ত্রণ করতে পারবে না।", "do not set up port forwarding on the router. With app lock on, someone else holding your phone still cannot control the PCs."),
            14, INK, false);
        body.setLineSpacing(0, 1.3f);
        scroll.addView(body);
        box.addView(scroll, lp(-1, dialogScrollHeight(480), 0));
        final AlertDialog guideDlg = new TrackedBuilder(this)
                .setTitle(t("সেটআপ নির্দেশিকা", "Setup guide"))
                .setView(box)
                .create();
        LinearLayout btnRow = new LinearLayout(this);
        btnRow.setOrientation(LinearLayout.HORIZONTAL);
        // Three same-style buttons in one row; widths follow label length
        // (OK is short) and fitButtonRow shrinks the shared text size if
        // needed so no label is clipped in either language.
        String dlLabel = t("ফাইল ডাউনলোড", "Download file");
        String wizLabel = t("ধাপে ধাপে সেটআপ", "Step-by-step setup");
        String okLabel = t("ঠিক আছে", "OK");
        Button dl = neutralButton(dlLabel, 0);
        Button wiz = neutralButton(wizLabel, 0);
        Button ok = filledButton(okLabel, 0);
        Button[] guideBtns = {dl, wiz, ok};
        for (Button b : guideBtns) {
            b.setTextSize(12);
            b.setSingleLine(true);
            b.setPadding(dp(4), 0, dp(4), 0);
        }
        dl.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { downloadPcSetup(); }
        });
        wiz.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { dismissSafe(guideDlg); setupWizard(0); }
        });
        ok.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { dismissSafe(guideDlg); }
        });
        btnRow.addView(dl, lp(0, ROW, 115));
        LinearLayout.LayoutParams bp1 = lp(0, ROW, 150);
        bp1.leftMargin = dp(6);
        btnRow.addView(wiz, bp1);
        LinearLayout.LayoutParams bp2 = lp(0, ROW, 75);
        bp2.leftMargin = dp(6);
        btnRow.addView(ok, bp2);
        LinearLayout.LayoutParams brp = lpTop(-1, -2, 0, 12);
        brp.bottomMargin = dp(4);
        box.setPadding(dp(20), dp(6), dp(20), dp(18));
        box.addView(btnRow, brp);
        guideDlg.show();
        fitButtonRow(guideBtns, new String[]{dlLabel, wizLabel, okLabel}, 12f);
        trackDialog(guideDlg);
    }

    LinearLayout dialogBox() {
        LinearLayout box = new LinearLayout(this);
        box.setOrientation(LinearLayout.VERTICAL);
        box.setPadding(dp(20), dp(6), dp(20), 0);
        return box;
    }

    void tokenDialog() { tokenDialogThen(null); }

    // Password field with a show/hide eye button (text, not numeric).
    LinearLayout eyeRow(final EditText f, final String showLabel,
            final String hideLabel) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.addView(f, lp(0, -2, 1));
        final ImageButton eyeBtn = iconButton(R.drawable.ic_eye, showLabel);
        LinearLayout.LayoutParams elp = lp(TOUCH, TOUCH, 0);
        elp.leftMargin = dp(6);
        row.addView(eyeBtn, elp);
        final boolean[] shown = {false};
        eyeBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                shown[0] = !shown[0];
                int sel = f.getSelectionStart();
                f.setInputType(InputType.TYPE_CLASS_TEXT | (shown[0]
                        ? InputType.TYPE_TEXT_VARIATION_VISIBLE_PASSWORD
                        : InputType.TYPE_TEXT_VARIATION_PASSWORD));
                if (sel >= 0) f.setSelection(Math.min(sel, f.getText().length()));
                eyeBtn.setImageDrawable(icon(shown[0] ? R.drawable.ic_eye_off : R.drawable.ic_eye, INK, 22));
                eyeBtn.setContentDescription(shown[0] ? hideLabel : showLabel);
            }
        });
        return row;
    }

    // Easy passphrase -> strong token. The same derivation runs in the
    // PC installer, so typing the same easy phrase on the phone and on
    // every PC produces the same token everywhere; nobody has to
    // memorise or type a long random token on 20 PCs. PBKDF2-HMAC-
    // SHA256 with 600,000 iterations makes guessing the phrase from a
    // leaked hash slow, and the agent lockout slows online guessing.
    // The phrase itself is never stored or sent: only the derived
    // token is kept (Keystore-encrypted) and sent to the PCs, exactly
    // like a token typed by hand, so old tokens keep working.
    static String normalizePassphrase(String phrase) {
        return phrase.trim().replaceAll("\\s+", " ");
    }

    static String deriveToken(String phrase) throws Exception {
        byte[] password = normalizePassphrase(phrase).getBytes("UTF-8");
        byte[] salt = "LabControl token v1".getBytes("UTF-8");
        Mac mac = Mac.getInstance("HmacSHA256");
        mac.init(new SecretKeySpec(password, "HmacSHA256"));
        byte[] block = new byte[salt.length + 4];
        System.arraycopy(salt, 0, block, 0, salt.length);
        block[block.length - 1] = 1; // block index 1, big-endian
        byte[] u = mac.doFinal(block);
        byte[] dk = u.clone();
        for (int i = 1; i < 600000; i++) {
            u = mac.doFinal(u);
            for (int j = 0; j < dk.length; j++) dk[j] ^= u[j];
        }
        // First 16 bytes (128 bits) as lowercase base32: 26 characters.
        final String alphabet = "abcdefghijklmnopqrstuvwxyz234567";
        StringBuilder sb = new StringBuilder("lc1-");
        int buffer = 0, bits = 0;
        for (int i = 0; i < 16; i++) {
            buffer = (buffer << 8) | (dk[i] & 0xFF);
            bits += 8;
            while (bits >= 5) {
                bits -= 5;
                sb.append(alphabet.charAt((buffer >>> bits) & 31));
            }
        }
        if (bits > 0) sb.append(alphabet.charAt((buffer << (5 - bits)) & 31));
        return sb.toString();
    }

    void tokenDialogThen(final Runnable after) {
        final AlertDialog[] dlgHolder = new AlertDialog[1];
        LinearLayout box = dialogBox();

        // Primary path: the owner's own Master password, same on
        // every PC. Nothing is generated for them.
        box.addView(text(t("মাস্টার পাসওয়ার্ড", "Master password"), 13, INK, true));
        final EditText passF = field(t("যেমন: amar lab pc 2027", "e.g. amar lab pc 2027"), true);
        box.addView(eyeRow(passF, t("password দেখুন", "Show password"),
                t("password লুকান", "Hide password")), lpTop(-1, -2, 0, 6));
        box.addView(text(t("নিজের পছন্দের password, সব পিসি ও ফোনে একই। কমপক্ষে ৬ অক্ষর, লম্বা হলে শক্তিশালী।",
                "Your own password, the same on every PC and the phone. At least 6 characters; longer is stronger."),
                12, MUTED, false), lpTop(-1, -2, 0, 6));
        final Button usePass = filledButton(t("এই password ব্যবহার করুন", "Use this password"), 0);
        box.addView(usePass, lpTop(-1, ROW, 0, 10));

        // Change the Master password on every PC from here, so the
        // owner does not walk to 20 PCs. The current password must
        // already work; a forgotten password is reset from here
        // (that PC's Windows administrator sign-in password).
        box.addView(text(t("সব পিসিতে password বদলান", "Change password on all PCs"), 13, INK, true), lpTop(-1, -2, 0, 18));
        final EditText newPassF = field(t("নতুন Master password", "New Master password"), true);
        box.addView(eyeRow(newPassF, t("password দেখুন", "Show password"),
                t("password লুকান", "Hide password")), lpTop(-1, -2, 0, 6));
        box.addView(text(t("আগে সব পিসি অন করে নিন। বন্ধ পিসিতে বদল হবে না, সেটিতে পরে PC setup থেকে reset করতে হবে।",
                "Turn all PCs on first. A PC that is off will not change; reset it later from Forgot password below."),
                12, MUTED, false), lpTop(-1, -2, 0, 6));
        final Button changeAllBtn = neutralButton(
                t("সব পিসিতে বদলান", "Change on all PCs"), 0);
        box.addView(changeAllBtn, lpTop(-1, ROW, 0, 8));

        // Forgot Master password: reset from the phone. The chosen
        // PC itself verifies its Windows administrator sign-in
        // password; a standard student account cannot pass.
        box.addView(text(t("Master password ভুলে গেছেন?",
                "Forgot Master password?"), 13, INK, true),
                lpTop(-1, -2, 0, 18));
        box.addView(text(t("সতর্কতা: এই password ল্যাবের Wi-Fi দিয়ে এনক্রিপশন ছাড়া যায়। শুধু বিশ্বস্ত ল্যাব নেটওয়ার্কে reset করুন।",
                "Warning: this password travels over the lab Wi-Fi without encryption. Reset only on a trusted lab network."),
                12, WARN, false), lpTop(-1, -2, 0, 6));
        box.addView(text(t("পিসি বেছে সেই পিসির Windows administrator account-এর sign-in password দিন। যাচাই হলে নতুন Master password বসবে।",
                "Choose a PC and give that PC's Windows administrator sign-in password. If it verifies, the new Master password is set."),
                12, MUTED, false), lpTop(-1, -2, 0, 6));
        final Pc[] resetPc = new Pc[1];
        final Button choosePcBtn = neutralButton(
                t("পিসি বাছুন", "Choose a PC"), 0);
        box.addView(choosePcBtn, lpTop(-1, ROW, 0, 8));
        final EditText winUserF = field(
                t("Windows administrator user name",
                        "Windows administrator user name"), false);
        box.addView(winUserF, lpTop(-1, -2, 0, 8));
        final EditText winPassF = field(
                t("Windows sign-in password",
                        "Windows sign-in password"), true);
        box.addView(eyeRow(winPassF,
                t("password দেখুন", "Show password"),
                t("password লুকান", "Hide password")),
                lpTop(-1, -2, 0, 8));
        final EditText resetNewF = field(
                t("নতুন Master password", "New Master password"), true);
        box.addView(eyeRow(resetNewF,
                t("password দেখুন", "Show password"),
                t("password লুকান", "Hide password")),
                lpTop(-1, -2, 0, 8));
        final Button resetBtn = neutralButton(
                t("Password reset করুন", "Reset password"), 0);
        box.addView(resetBtn, lpTop(-1, ROW, 0, 8));
        choosePcBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                final List<Pc> list = currentPcs();
                if (list.isEmpty()) {
                    toast(t("এই Wi-Fi-তে কোনো পিসি যুক্ত নেই",
                            "No PCs are added on this Wi-Fi"));
                    return;
                }
                String[] names = new String[list.size()];
                for (int i = 0; i < list.size(); i++)
                    names[i] = list.get(i).name + "  (" +
                            list.get(i).ip + ")";
                new TrackedBuilder(MainActivity.this)
                        .setTitle(t("পিসি বাছুন", "Choose a PC"))
                        .setItems(names,
                            new DialogInterface.OnClickListener() {
                            public void onClick(DialogInterface di,
                                    int which) {
                                resetPc[0] = list.get(which);
                                choosePcBtn.setText(
                                        list.get(which).name);
                            }
                        }).show();
            }
        });
        resetBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                resetPasswordOnPc(resetPc[0],
                        winUserF.getText().toString(),
                        winPassF.getText().toString(),
                        resetNewF.getText().toString(), dlgHolder[0]);
            }
        });

        ScrollView scroll = new ScrollView(this);
        scroll.addView(box);
        AlertDialog.Builder b = new TrackedBuilder(this)
                .setTitle(t("মাস্টার পাসওয়ার্ড", "Master password"))
                .setView(scroll)
                .setPositiveButton(t("সংরক্ষণ", "Save"), null)
                .setNegativeButton(t("বাতিল", "Cancel"), null);
        if (!token().isEmpty()) {
            b.setNeutralButton(t("মুছুন", "Delete"), new DialogInterface.OnClickListener() {
                public void onClick(DialogInterface di, int w) {
                    clearToken();
                    toast(t("Password মুছে ফেলা হয়েছে। পিসিতে কমান্ড পাঠাতে আবার password দিতে হবে।", "Password deleted. Enter the password again to send commands to PCs."));
                    refreshAll();
                }
            });
        }
        final AlertDialog dlg = b.create();
        dlgHolder[0] = dlg;

        final Runnable savePassphrase = new Runnable() {
            public void run() {
                final String phrase = normalizePassphrase(passF.getText().toString());
                if (phrase.length() < 6) {
                    toast(t("Password কমপক্ষে ৬ অক্ষর হতে হবে", "Password must be at least 6 characters"));
                    return;
                }
                usePass.setEnabled(false);
                usePass.setText(t("অপেক্ষা করুন...", "Please wait..."));
                pool.execute(new Runnable() {
                    public void run() {
                        String derived = null;
                        try { derived = deriveToken(phrase); } catch (Exception ignored) { }
                        final String result = derived;
                        ui.post(new Runnable() {
                            public void run() {
                                if (result == null) {
                                    usePass.setEnabled(true);
                                    usePass.setText(t("এই password ব্যবহার করুন", "Use this password"));
                                    toast(t("Password সংরক্ষণ করা যায়নি", "Could not save the password"));
                                    return;
                                }
                                saveToken(result);
                                toast(t("Password সংরক্ষিত হয়েছে", "Password saved"));
                                dismissSafe(dlg);
                                if (after != null) after.run(); else refreshAll();
                            }
                        });
                    }
                });
            }
        };
        usePass.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { savePassphrase.run(); }
        });
        changeAllBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                changePasswordOnAllPcs(
                        newPassF.getText().toString(), dlg);
            }
        });
        dlg.setOnShowListener(new DialogInterface.OnShowListener() {
            public void onShow(DialogInterface di) {
                dlg.getButton(AlertDialog.BUTTON_POSITIVE)
                        .setOnClickListener(new View.OnClickListener() {
                            public void onClick(View v) {
                                if (normalizePassphrase(passF.getText().toString()).isEmpty()) {
                                    toast(t("Master password লিখুন", "Type the Master password"));
                                    return;
                                }
                                savePassphrase.run();
                            }
                        });
            }
        });
        dlg.show();
    }

    // Forgot Master password reset from the phone: the PC
    // verifies its own Windows administrator sign-in password
    // (agent lockout applies), then stores the new derived hash.
    void resetPasswordOnPc(final Pc pc, String rawUser,
            final String winPass, String rawNew,
            final AlertDialog parent) {
        final String user = rawUser == null ? "" : rawUser.trim();
        final String phrase = normalizePassphrase(rawNew);
        if (pc == null) {
            toast(t("আগে পিসি বাছুন", "Choose a PC first"));
            return;
        }
        if (user.isEmpty() || winPass == null || winPass.isEmpty()) {
            toast(t("Windows administrator user name ও sign-in password দিন",
                    "Give the Windows administrator user name and sign-in password"));
            return;
        }
        if (phrase.length() < 6) {
            toast(t("নতুন password কমপক্ষে ৬ অক্ষর হতে হবে",
                    "New password must be at least 6 characters"));
            return;
        }
        pool.execute(new Runnable() {
            public void run() {
                String derived = null;
                try { derived = deriveToken(phrase); }
                catch (Exception ignored) { }
                final String newToken = derived;
                String result = null;
                if (newToken != null) {
                    HttpURLConnection conn = null;
                    try {
                        URL url = new URL("http://" + pc.ip + ":" +
                                PORT + "/password/reset");
                        conn = (HttpURLConnection)
                                url.openConnection();
                        conn.setRequestMethod("POST");
                        conn.setConnectTimeout(5000);
                        conn.setReadTimeout(10000);
                        conn.setDoOutput(true);
                        conn.setRequestProperty("Content-Type",
                                "application/json");
                        JSONObject body = new JSONObject();
                        body.put("username", user);
                        body.put("windowsPassword", winPass);
                        body.put("newToken", newToken);
                        byte[] bytes = body.toString().getBytes(
                                Charset.forName("UTF-8"));
                        OutputStream os = conn.getOutputStream();
                        os.write(bytes);
                        os.close();
                        int code = conn.getResponseCode();
                        InputStream is = code >= 400
                                ? conn.getErrorStream()
                                : conn.getInputStream();
                        StringBuilder sb = new StringBuilder();
                        if (is != null) {
                            BufferedReader br = new BufferedReader(
                                new InputStreamReader(is,
                                    Charset.forName("UTF-8")));
                            String line;
                            while ((line = br.readLine()) != null)
                                sb.append(line);
                            br.close();
                        }
                        JSONObject json =
                                new JSONObject(sb.toString());
                        if (code == 200 &&
                                json.optBoolean("ok", false))
                            result = "";
                        else
                            result = json.optString("message",
                                    t("Reset হয়নি", "Reset failed"));
                    } catch (Exception e) {
                        result = t("পিসিতে সাড়া পাওয়া যায়নি। পিসি অন আছে তো?",
                                "The PC did not answer. Is it on?");
                    } finally {
                        if (conn != null) conn.disconnect();
                    }
                }
                final String outcome = result;
                ui.post(new Runnable() {
                    public void run() {
                        if (newToken == null) {
                            toast(t("Password তৈরি করা যায়নি",
                                    "Could not prepare the password"));
                            return;
                        }
                        if (outcome != null && outcome.isEmpty()) {
                            saveToken(newToken);
                            toast(t("Master password reset হয়েছে, ফোনে সংরক্ষিত হয়েছে",
                                    "Master password reset and saved on the phone"));
                            if (parent != null) dismissSafe(parent);
                            refreshAll();
                        } else {
                            toast(outcome == null
                                    ? t("Reset হয়নি", "Reset failed")
                                    : outcome);
                        }
                    }
                });
            }
        });
    }

    // Change the Master password on every PC on this Wi-Fi from the
    // phone. Each PC first proves the current password (agent
    // lockout applies), then stores only the new derived hash.
    // PCs that are off or unreachable keep the old password; they
    // are named in the result and can be reset from the phone
    // (that PC's Windows administrator sign-in password).
    void changePasswordOnAllPcs(String rawNew, final AlertDialog parent) {
        final String phrase = normalizePassphrase(rawNew);
        if (token().isEmpty()) {
            toast(t("আগে বর্তমান password দিন", "Enter the current password first"));
            return;
        }
        if (phrase.length() < 6) {
            toast(t("নতুন password কমপক্ষে ৬ অক্ষর হতে হবে",
                    "New password must be at least 6 characters"));
            return;
        }
        final List<Pc> targets = currentPcs();
        if (targets.isEmpty()) {
            toast(t("এই Wi-Fi-তে কোনো পিসি যুক্ত নেই",
                    "No PCs are added on this Wi-Fi"));
            return;
        }
        new TrackedBuilder(this)
                .setTitle(t("সব পিসিতে password বদলান", "Change password on all PCs"))
                .setMessage(t("এই Wi-Fi-র " + targets.size() + "টি পিসিতে নতুন password বসবে। সব পিসি অন আছে তো?",
                        "The new password will be set on " + targets.size() + " PCs on this Wi-Fi. Are they all on?"))
                .setPositiveButton(t("বদলান", "Change"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) {
                        pool.execute(new Runnable() {
                            public void run() {
                                String derived = null;
                                try { derived = deriveToken(phrase); }
                                catch (Exception ignored) { }
                                final String newToken = derived;
                                final List<String> done = new ArrayList<String>();
                                final List<String> failed = new ArrayList<String>();
                                if (newToken != null) {
                                    for (Pc pc : targets) {
                                        if (changePasswordOnPc(pc, newToken))
                                            done.add(pc.name);
                                        else
                                            failed.add(pc.name);
                                    }
                                }
                                ui.post(new Runnable() {
                                    public void run() {
                                        if (newToken == null) {
                                            toast(t("Password তৈরি করা যায়নি",
                                                    "Could not prepare the password"));
                                            return;
                                        }
                                        StringBuilder msg = new StringBuilder();
                                        msg.append(t("বদল হয়েছে: ", "Changed: "))
                                                .append(done.size())
                                                .append(t("টি পিসি", " PCs"));
                                        if (!failed.isEmpty()) {
                                            msg.append("\n").append(t("হয়নি: ", "Not changed: "));
                                            for (int i = 0; i < failed.size(); i++) {
                                                if (i > 0) msg.append(", ");
                                                msg.append(failed.get(i));
                                            }
                                            msg.append("\n").append(t(
                                                    "ওই পিসিগুলো অন করে আবার চেষ্টা করুন, অথবা নিচের Forgot password থেকে reset করুন।",
                                                    "Turn those PCs on and try again, or reset them from Forgot password."));
                                        }
                                        if (!done.isEmpty()) {
                                            saveToken(newToken);
                                            msg.append("\n").append(t(
                                                    "ফোনে নতুন password সংরক্ষিত হয়েছে।",
                                                    "The new password is saved on the phone."));
                                        }
                                        new TrackedBuilder(MainActivity.this)
                                                .setTitle(t("Password বদল", "Password change"))
                                                .setMessage(msg.toString())
                                                .setPositiveButton(t("ঠিক আছে", "OK"), null)
                                                .show();
                                        if (!done.isEmpty() && parent != null)
                                            dismissSafe(parent);
                                        refreshAll();
                                    }
                                });
                            }
                        });
                    }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null)
                .show();
    }

    boolean changePasswordOnPc(Pc pc, String newToken) {
        HttpURLConnection conn = null;
        try {
            URL url = new URL("http://" + pc.ip + ":" + PORT
                    + "/password/change");
            conn = (HttpURLConnection) url.openConnection();
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(8000);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json");
            JSONObject body = new JSONObject();
            body.put("token", token());
            body.put("newToken", newToken);
            byte[] bytes = body.toString().getBytes(Charset.forName("UTF-8"));
            OutputStream os = conn.getOutputStream();
            os.write(bytes);
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream()
                    : conn.getInputStream();
            StringBuilder sb = new StringBuilder();
            if (is != null) {
                BufferedReader br = new BufferedReader(
                        new InputStreamReader(is, Charset.forName("UTF-8")));
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
                br.close();
            }
            return code == 200 && new JSONObject(sb.toString())
                    .optBoolean("ok", false);
        } catch (Exception e) {
            return false;
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    void manualAddDialog() {
        LinearLayout box = dialogBox();
        final EditText nameF = field(t("পিসির নাম  •  যেমন PC-01", "PC name  •  e.g. PC-01"), false);
        final EditText ipF = field(t("IP ঠিকানা  •  যেমন 192.168.0.101", "IP address  •  e.g. 192.168.0.101"), false);
        final EditText macF = field(t("MAC ঠিকানা  •  অন করার জন্য ঐচ্ছিক", "MAC address  •  optional, for turning on"), false);
        final EditText groupF = field(t("গ্রুপ  •  যেমন ল্যাব-১ (ঐচ্ছিক)", "Group  •  e.g. Lab-1 (optional)"), false);
        box.addView(nameF);
        box.addView(ipF, lpTop(-1, -2, 0, 8));
        box.addView(macF, lpTop(-1, -2, 0, 8));
        box.addView(groupF, lpTop(-1, -2, 0, 8));
        final AlertDialog addDlg = new TrackedBuilder(this)
                .setTitle(t("ম্যানুয়ালি পিসি যোগ করুন", "Add a PC manually"))
                .setView(box)
                .setPositiveButton(t("যোগ করুন", "Add"), null)
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
        addDlg.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(new View.OnClickListener() {
                    public void onClick(View v) {
                        String ip = ipF.getText().toString().trim();
                        String name = nameF.getText().toString().trim();
                        String macRaw = macF.getText().toString().trim();
                        String group = groupF.getText().toString().trim();
                        if (!validIp(ip)) { toast(t("সঠিক IP ঠিকানা দিন", "Enter a valid IP address")); return; }
                        String mac = macRaw.isEmpty() ? "" : normalizeMac(macRaw);
                        if (mac == null) { toast(t("MAC ঠিকানা ঠিক নয় (যেমন AA:BB:CC:DD:EE:FF)", "MAC address is not valid (e.g. AA:BB:CC:DD:EE:FF)")); return; }
                        Pc pc = findByIp(ip);
                        if (pc == null) { pc = new Pc(name.isEmpty() ? ip : name, ip, mac); pcs.add(pc); }
                        else { if (!name.isEmpty()) pc.name = name; if (!mac.isEmpty()) pc.mac = mac; }
                        if (!group.isEmpty()) pc.group = group;
                        pc.net = networkKey();
                        save(); render();
                        toast(pc.name + t(" যোগ হয়েছে", " added"));
                        dismissSafe(addDlg);
                        refreshOne(pc, null);
                    }
        });
    }

    LinearLayout card() {
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.VERTICAL);
        c.setBackground(bordered(SURFACE, 16));
        c.setPadding(dp(16), dp(16), dp(16), dp(16));
        return c;
    }

    void toast(final String s) {
        ui.post(new Runnable() {
            public void run() { Toast.makeText(MainActivity.this, s, Toast.LENGTH_SHORT).show(); }
        });
    }

    SecretKey tokenKey() throws Exception {
        KeyStore ks = KeyStore.getInstance("AndroidKeyStore");
        ks.load(null);
        if (!ks.containsAlias(TOKEN_KEY_ALIAS)) {
            KeyGenerator kg = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
            kg.init(new KeyGenParameterSpec.Builder(TOKEN_KEY_ALIAS,
                    KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                    .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                    .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                    .setKeySize(256)
                    .build());
            return kg.generateKey();
        }
        return (SecretKey) ks.getKey(TOKEN_KEY_ALIAS, null);
    }

    void saveToken(String plain) {
        try {
            Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
            c.init(Cipher.ENCRYPT_MODE, tokenKey());
            byte[] enc = c.doFinal(plain.getBytes("UTF-8"));
            String v = Base64.encodeToString(c.getIV(), Base64.NO_WRAP) + ":"
                    + Base64.encodeToString(enc, Base64.NO_WRAP);
            prefs.edit().putString("token_enc", v).remove("token").apply();
            cachedToken = plain.trim();
        } catch (Exception e) {
            toast(t("Master password সংরক্ষণ করা যায়নি", "Master password could not be saved"));
        }
    }

    void clearToken() {
        cachedToken = "";
        prefs.edit().remove("token_enc").remove("token").apply();
    }

    String token() {
        if (cachedToken != null) return cachedToken;
        try {
            String v = prefs.getString("token_enc", null);
            if (v == null) { cachedToken = ""; return ""; }
            String[] parts = v.split(":");
            if (parts.length != 2) { cachedToken = ""; return ""; }
            Cipher c = Cipher.getInstance("AES/GCM/NoPadding");
            c.init(Cipher.DECRYPT_MODE, tokenKey(),
                    new GCMParameterSpec(128, Base64.decode(parts[0], Base64.NO_WRAP)));
            cachedToken = new String(c.doFinal(Base64.decode(parts[1], Base64.NO_WRAP)), "UTF-8").trim();
            return cachedToken;
        } catch (Exception e) {
            return "";
        }
    }

    // move a token saved by older versions (plain text) into the Keystore-encrypted store
    void migrateToken() {
        String legacy = prefs.getString("token", null);
        if (legacy != null) saveToken(legacy.trim());
    }


    Pc findByIp(String ip) {
        for (Pc p : pcs) if (p.ip.equals(ip)) return p;
        return null;
    }

    // Same IP can exist on two Wi-Fi networks; match within the network first.
    Pc findByIpOnNetwork(String ip, String key) {
        Pc legacy = null;
        for (Pc p : pcs) {
            if (!p.ip.equals(ip)) continue;
            if (key.equals(p.net)) return p;
            if (p.net == null || p.net.isEmpty()) legacy = p;
        }
        return legacy;
    }

    // One-time cleanup: lab profiles were removed; bring the active
    // profile's token and PC list back to the single store.
    void removeProfiles() {
        if (prefs.getString("profiles", null) == null) return;
        int idx = prefs.getInt("active_profile", 0);
        SharedPreferences.Editor e = prefs.edit();
        String pcsJson = prefs.getString("pcs_" + idx, null);
        if (pcsJson != null) e.putString("pcs", pcsJson);
        String tok = prefs.getString("token_enc_" + idx, null);
        if (tok != null) e.putString("token_enc", tok);
        e.remove("profiles").remove("active_profile");
        for (int i = 0; i < 20; i++) {
            e.remove("pcs_" + i).remove("token_enc_" + i);
        }
        e.apply();
    }

    void load() {
        pcs.clear();
        try {
            JSONArray arr = new JSONArray(prefs.getString("pcs", "[]"));
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.getJSONObject(i);
                Pc p = new Pc(o.optString("name"), o.optString("ip"), o.optString("mac"));
                p.group = o.optString("group");
                p.net = o.optString("net");
                p.lastSeen = o.optLong("seen", 0);
                p.agentVersion = o.optString("agent", "");
                p.agentNoVersion = o.optBoolean("agentOld", false);
                pcs.add(p);
            }
        } catch (Exception ignored) {}
    }

    synchronized void save() {
        try {
            JSONArray arr = new JSONArray();
            for (Pc p : pcs) {
                JSONObject o = new JSONObject();
                o.put("name", p.name); o.put("ip", p.ip); o.put("mac", p.mac);
                o.put("group", p.group); o.put("seen", p.lastSeen); o.put("net", p.net);
                o.put("agent", p.agentVersion);
                o.put("agentOld", p.agentNoVersion);
                arr.put(o);
            }
            prefs.edit().putString("pcs", arr.toString()).apply();
        } catch (Exception ignored) {}
    }

    void render() {
        ui.post(new Runnable() {
            public void run() { renderNow(); }
        });
    }

    void renderNow() {
        // Posted renders can arrive while the PIN gate is showing (before the
        // main UI exists) or after the Activity is going away: nothing to draw.
        if (listLayout == null || statsView == null || !mainBuilt) return;
        refreshBulkLabels();
        refreshSelectAllBox();
        updateMenuBadge();
        List<Pc> current = currentPcs();
        int on = 0;
        for (Pc p : current) if (p.status == 1) on++;
        statsView.setText(current.isEmpty() ? t("এই Wi-Fi-তে কোনো পিসি যুক্ত নেই", "No PCs added on this Wi-Fi")
                : (on + " / " + current.size() + t(" পিসি অনলাইন", " PCs online")));
        listLayout.removeAllViews();

        if (phoneIp() == null) listLayout.addView(wifiBanner());              // (10)
        if (!current.isEmpty()) listLayout.addView(filterBar());               // (5)
        if (selectMode) listLayout.addView(selectBar());                      // (4)

        if (current.isEmpty()) {
            LinearLayout empty = card();
            empty.setGravity(Gravity.CENTER);
            empty.setPadding(dp(20), dp(30), dp(20), dp(30));
            ImageView iconView = new ImageView(this);
            iconView.setImageDrawable(icon(R.drawable.ic_monitor, MUTED, 36));
            LinearLayout.LayoutParams ivp = lp(dp(36), dp(36), 0);
            ivp.gravity = Gravity.CENTER_HORIZONTAL;
            empty.addView(iconView, ivp);
            TextView title = text(t("এখনো কোনো পিসি যোগ করা হয়নি", "No PCs added yet"), 15, INK, true);
            title.setGravity(Gravity.CENTER);
            empty.addView(title, lpTop(-1, -2, 0, 12));
            TextView desc = text(t("উপরের \"নেটওয়ার্কে পিসি খুঁজুন\" চাপলেই ল্যাবের পিসিগুলো তালিকায় চলে আসবে।", "Tap \"Find PCs on the network\" above and the lab PCs will appear in the list."), 12, MUTED, false);
            desc.setGravity(Gravity.CENTER);
            empty.addView(desc, lpTop(-1, -2, 0, 5));
            listLayout.addView(empty);
            return;
        }

        List<Pc> visible = visiblePcs();
        if (visible.isEmpty()) {
            TextView none = text(t("এই Wi-Fi বা ফিল্টারে কোনো পিসি নেই", "No PCs on this Wi-Fi or in this filter"), 13, MUTED, false);
            none.setGravity(Gravity.CENTER);
            listLayout.addView(none, lpTop(-1, -2, 0, 24));
            return;
        }
        for (Pc pc : visible) listLayout.addView(selectMode ? compactCard(pc) : pcCard(pc));
    }

    boolean safeToUpdateFromApp(Pc pc) {
        return !pc.agentVersion.isEmpty()
                && compareVersions(pc.agentVersion,
                        MIN_SAFE_UPDATER_VERSION) >= 0;
    }


    int statusColor(int status, Boolean locked) {
        switch (status) {
            case 1:  return locked != null && locked ? BAD : OK;
            case 2:  return BAD;
            case 3:  return WARN;
            case 4:  return BAD;
            default: return MUTED;
        }
    }

    View statusDot(int status, Boolean locked) {
        View dot = new View(this);
        GradientDrawable g = new GradientDrawable();
        g.setShape(GradientDrawable.OVAL);
        g.setColor(statusColor(status, locked));
        dot.setBackground(g);
        return dot;
    }

    // A short label only where color alone would be ambiguous: the lock
    // state (when known) and a wrong-token error. Plain online/offline/
    // busy/unknown get no label at all -- just the dot above.
    String statusLabel(int status, Boolean locked) {
        if (status == 1 && locked != null) return locked ? t("লকড", "Locked") : t("আনলকড", "Unlocked");
        if (status == 4) return t("Master password ভুল", "Wrong Master password");
        return null;
    }

    View pcCard(final Pc pc) {
        final Job job = pc.job;
        final boolean busy = job != null;
        final boolean on = !busy && pc.status == 1;
        final List<Button> others = new ArrayList<Button>();

        LinearLayout c = card();
        LinearLayout.LayoutParams cp = lp(-1, -2, 0);
        cp.bottomMargin = dp(12);
        c.setLayoutParams(cp);
        c.setOnLongClickListener(new View.OnLongClickListener() {
            public boolean onLongClick(View v) {
                buzz(35);
                enterSelect(pc);
                return true;
            }
        });

        LinearLayout top = new LinearLayout(this);
        top.setOrientation(LinearLayout.HORIZONTAL);
        top.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout titleBox = new LinearLayout(this);
        titleBox.setOrientation(LinearLayout.VERTICAL);
        top.addView(titleBox, lp(0, -2, 1));

        // name row: a status dot at the very start, then name, then group
        LinearLayout nameRow = new LinearLayout(this);
        nameRow.setOrientation(LinearLayout.HORIZONTAL);
        nameRow.setGravity(Gravity.CENTER_VERTICAL);

        int st = busy ? 3 : pc.status;
        Boolean lk = busy ? null : pc.locked;
        LinearLayout.LayoutParams dotLp = lp(dp(9), dp(9), 0);
        dotLp.rightMargin = dp(8);
        nameRow.addView(statusDot(st, lk), dotLp);

        TextView nameView = text(pc.name, 16, INK, true);
        nameView.setSingleLine(true);
        nameView.setEllipsize(android.text.TextUtils.TruncateAt.END);
        nameRow.addView(nameView, lp(0, -2, 1));

        String stLabel = statusLabel(st, lk);
        if (stLabel != null) {
            LinearLayout.LayoutParams lblLp = lp(-2, -2, 0);
            lblLp.leftMargin = dp(6);
            nameRow.addView(text(stLabel, 11, statusColor(st, lk), true), lblLp);
        }
        if (!pc.group.isEmpty()) {
            LinearLayout.LayoutParams glp = lp(-2, -2, 0);
            glp.leftMargin = dp(6);
            nameRow.addView(text(pc.group, 11, MUTED, false), glp);
        }
        titleBox.addView(nameRow);

        // ip / mac row: long-press either to copy it
        LinearLayout idRow = new LinearLayout(this);
        idRow.setOrientation(LinearLayout.HORIZONTAL);
        TextView ipView = text(pc.ip, 12, MUTED, false);
        ipView.setOnLongClickListener(new View.OnLongClickListener() {
            public boolean onLongClick(View v) { copyToClipboard(t("IP ঠিকানা", "IP address"), pc.ip); return true; }
        });
        idRow.addView(ipView);
        if (!pc.mac.isEmpty()) {
            idRow.addView(text("  •  ", 12, MUTED, false));
            TextView macView = text(pc.mac, 12, MUTED, false);
            macView.setOnLongClickListener(new View.OnLongClickListener() {
                public boolean onLongClick(View v) { copyToClipboard(t("MAC ঠিকানা", "MAC address"), pc.mac); return true; }
            });
            idRow.addView(macView);
        }
        titleBox.addView(idRow, lpTop(-1, -2, 0, 5));

        if (!on && pc.lastSeen > 0) {
            titleBox.addView(text(t("শেষ সাড়া: ", "Last response: ") + ago(pc.lastSeen), 11, MUTED, false), lpTop(-1, -2, 0, 3));
        }

        // Power: off -> wake and unlock. While waking, tapping again cancels.
        ImageButton power = new ImageButton(this);
        boolean waking = busy && job.action.equals("wake");
        int powerTint = on ? OK : busy ? WARN : ACCENT;
        int powerBg = on ? OK_SOFT : busy ? WARN_SOFT : ACCENT_SOFT;
        GradientDrawable circle = new GradientDrawable();
        circle.setShape(GradientDrawable.OVAL);
        circle.setColor(powerBg);
        power.setBackground(ripple(circle));
        power.setImageDrawable(icon(R.drawable.ic_power, powerTint, 22));
        power.setPadding(dp(13), dp(13), dp(13), dp(13));
        power.setStateListAnimator(null);
        power.setElevation(0);
        power.setContentDescription(on ? t("পিসি চালু আছে", "PC is on") : waking ? t("থামান", "Stop") : t("চালু করে আনলক করুন", "Turn on and unlock"));
        power.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                if (pc.job != null && pc.job.action.equals("wake")) cancelPc(pc);
                else if (pc.job != null) toast(t("এই পিসিতে একটি কাজ চলছে", "An action is already running on this PC"));
                else if (pc.status == 1) toast(pc.name + t(" ইতিমধ্যে চালু আছে", " is already on"));
                else wakeAndUnlockOne(pc);
            }
        });
        LinearLayout.LayoutParams pp = lp(TOUCH, TOUCH, 0);
        pp.leftMargin = dp(10);
        top.addView(power, pp);
        c.addView(top);

        if (pc.mac.isEmpty()) {
            c.addView(text(t("অন করতে MAC ঠিকানা লাগবে। সম্পাদনা থেকে যোগ করুন।", "A MAC address is needed to turn it on. Add it from Edit."), 11, WARN, false),
                    lpTop(-1, -2, 0, 8));
        }
        // Hide the message once a PC is stably online: the dot, the lock
        // label and the name above it already say everything a routine
        // "it's on"-type status message would repeat. Still show it while
        // a job is in progress (e.g. t("...পাঠানো হচ্ছে", "...sending")) or when something
        // needs attention (offline, busy result, wrong token).
        if (!pc.msg.isEmpty() && !(pc.status == 1 && !busy)) {
            c.addView(text(pc.msg, 12, (pc.status == 2 || pc.status == 4) && !busy ? BAD : MUTED, false),
                    lpTop(-1, -2, 0, 8));
        }

        // primary: lock / unlock
        LinearLayout primary = new LinearLayout(this);
        primary.setOrientation(LinearLayout.HORIZONTAL);
        c.addView(primary, lpTop(-1, -2, 0, 14));
        Button lock = neutralButton(t("লক", "Lock"), R.drawable.ic_lock);
        styleRunning(lock, busy && job.action.equals("lock"), busy, others);
        lock.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { actionTap(pc, "lock", false); }
        });
        Button unlock = filledButton(t("আনলক", "Unlock"), R.drawable.ic_unlock);
        styleRunning(unlock, busy && job.action.equals("unlock"), busy, others);
        unlock.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { actionTap(pc, "unlock", false); }
        });
        primary.addView(lock, lp(0, ROW, 1));
        primary.addView(gap(8), lp(dp(8), 1, 0));
        primary.addView(unlock, lp(0, ROW, 1));

        // secondary: sleep / restart / shutdown (shutdown red, confirmed)
        LinearLayout secondary = new LinearLayout(this);
        secondary.setOrientation(LinearLayout.HORIZONTAL);
        c.addView(secondary, lpTop(-1, -2, 0, 8));
        String[] acts = {"sleep", "restart", "shutdown"};
        String[] actLabels = {t("স্লিপ", "Sleep"), t("রিস্টার্ট", "Restart"), t("বন্ধ", "Shut down")};
        int[] actIcons = {R.drawable.ic_moon, R.drawable.ic_restart, R.drawable.ic_power};
        int[] actFg = {MUTED, MUTED, BAD};
        int[] actBg = {NEUTRAL_SOFT, NEUTRAL_SOFT, BAD_SOFT};
        for (int i = 0; i < acts.length; i++) {
            final String action = acts[i];
            Button b = baseButton(actLabels[i], actFg[i], actBg[i], false);
            b.setTextSize(12);
            b.setPadding(dp(2), dp(6), dp(2), dp(6));
            b.setCompoundDrawables(null, icon(actIcons[i], actFg[i], 17), null, null);
            b.setCompoundDrawablePadding(dp(3));
            styleRunning(b, busy && job.action.equals(action), busy, others);
            b.setOnClickListener(new View.OnClickListener() {
                public void onClick(View v) { actionTap(pc, action, true); }
            });
            if (i > 0) secondary.addView(gap(6), lp(dp(6), 1, 0));
            secondary.addView(b, lp(0, dp(50), 1));
        }

        // manage: edit / remove
        LinearLayout manage = new LinearLayout(this);
        manage.setOrientation(LinearLayout.HORIZONTAL);
        manage.setGravity(Gravity.END | Gravity.CENTER_VERTICAL);
        c.addView(manage, lpTop(-1, -2, 0, 6));
        Button edit = baseButton(t("সম্পাদনা", "Edit"), MUTED, 0x00000000, false);
        edit.setTextSize(12);
        setIconLabel(edit, t("সম্পাদনা", "Edit"), R.drawable.ic_edit, MUTED, 15);
        edit.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { editDialog(pc); } });
        Button remove = baseButton(t("মুছুন", "Delete"), BAD, 0x00000000, false);
        remove.setTextSize(12);
        setIconLabel(remove, t("মুছুন", "Delete"), R.drawable.ic_trash, BAD, 15);
        remove.setOnClickListener(new View.OnClickListener() { public void onClick(View v) {
            AlertDialog.Builder b = new TrackedBuilder(MainActivity.this)
                .setMessage(pc.name + t(" তালিকা থেকে মুছবেন?", " — remove from the list?"));
            b.setPositiveButton(t("মুছুন", "Delete"), new DialogInterface.OnClickListener() {
                public void onClick(DialogInterface di, int w) { pcs.remove(pc); save(); render(); }
            });
            b.setNegativeButton(t("বাতিল", "Cancel"), null).show();
        }});
        Button files = baseButton(t("ফাইল", "Files"), ACCENT, 0x00000000, false);
        files.setTextSize(12);
        files.setTypeface(Typeface.DEFAULT_BOLD);
        setIconLabel(files, t("ফাইল", "Files"), R.drawable.ic_file, ACCENT, 15);
        files.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { filesDialog(pc); }
        });
        manage.addView(files, lp(-2, SMALL, 0));
        manage.addView(gap(4), lp(0, 1, 1));
        manage.addView(edit, lp(-2, SMALL, 0));
        manage.addView(gap(4), lp(dp(4), 1, 0));
        manage.addView(remove, lp(-2, SMALL, 0));

        // while one action runs, the other buttons on this PC are off
        for (Button b : others) { b.setEnabled(false); b.setAlpha(0.45f); }
        return c;
    }

    // A button that is running shows t("থামান", "Stop") and stays tappable; the rest are inactive.
    void styleRunning(Button b, boolean mine, boolean busy, List<Button> others) {
        if (mine) {
            b.setText(t("থামান", "Stop"));
            b.setCompoundDrawables(null, null, null, null);
            b.setTextColor(BAD);
            b.setBackground(ripple(bordered(BAD_SOFT, 12)));
        } else if (busy) {
            others.add(b);
        }
    }

    // Tap on a card button: cancel if it is the one running, otherwise start it.
    void actionTap(Pc pc, String action, boolean confirmFirst) {
        if (pc.job != null && pc.job.action.equals(action)) { cancelPc(pc); return; }
        if (confirmFirst) confirmThen(pc, action);
        else doAction(pc, action);
    }

    void editDialog(final Pc pc) {
        LinearLayout box = dialogBox();
        final EditText nameF = field(t("নাম", "Name"), false);
        nameF.setText(pc.name);
        final EditText groupF = field(t("গ্রুপ (যেমন ল্যাব-১), ঐচ্ছিক", "Group (e.g. Lab-1), optional"), false);
        groupF.setText(pc.group);
        final EditText macF = field(t("MAC ঠিকানা (AA:BB:CC:DD:EE:FF)", "MAC address (AA:BB:CC:DD:EE:FF)"), false);
        macF.setText(pc.mac);
        box.addView(nameF);
        box.addView(macF, lpTop(-1, -2, 0, 8));
        box.addView(groupF, lpTop(-1, -2, 0, 8));
        final AlertDialog editDlg = new TrackedBuilder(this)
                .setTitle(pc.ip)
                .setView(box)
                .setPositiveButton(t("সংরক্ষণ", "Save"), null)
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
        editDlg.getButton(AlertDialog.BUTTON_POSITIVE).setOnClickListener(new View.OnClickListener() {
                    public void onClick(View v) {
                        String macRaw = macF.getText().toString().trim();
                        String mac = macRaw.isEmpty() ? "" : normalizeMac(macRaw);
                        if (mac == null) { toast(t("MAC ঠিকানা ঠিক নয়", "MAC address is not valid")); return; }
                        String n = nameF.getText().toString().trim();
                        if (!n.isEmpty()) pc.name = n;
                        pc.group = groupF.getText().toString().trim();
                        pc.mac = mac;
                        save(); render();
                        dismissSafe(editDlg);
                    }
        });
    }

    String label(String action) {
        if (action.equals("unlock")) return t("আনলক", "Unlock");
        if (action.equals("lock")) return t("লক", "Lock");
        if (action.equals("sleep")) return t("স্লিপ", "Sleep");
        if (action.equals("restart")) return t("রিস্টার্ট", "Restart");
        if (action.equals("shutdown")) return t("বন্ধ", "Shut down");
        if (action.equals("test")) return t("টেস্ট", "Test");
        if (action.equals("file_send")) return t("ফাইল পাঠানো", "File sent");
        if (action.equals("file_get")) return t("ফাইল আনা", "File received");
        if (action.equals("agent_update")) return t("পিসি আপডেট", "PC update");
        return t("অবস্থা যাচাই", "Check status");
    }

    // History entries keep the action text from when they were recorded,
    // so map the known labels to the language chosen now.
    String historyActionText(String stored) {
        String[][] pairs = {
            {"আনলক", "Unlock"}, {"লক", "Lock"}, {"স্লিপ", "Sleep"},
            {"রিস্টার্ট", "Restart"}, {"বন্ধ", "Shut down"}, {"টেস্ট", "Test"},
            {"অবস্থা যাচাই", "Check status"},
            {"সময়সূচি: বন্ধ", "Schedule: shut down"},
            {"সময়সূচি: চালু ও আনলক", "Schedule: turn on & unlock"},
            {"সব চালু ও আনলক", "Turn on & unlock all"},
            {"ফাইল পাঠানো", "File sent"}, {"ফাইল আনা", "File received"},
            {"পিসি আপডেট", "PC update"},
        };
        for (String[] p : pairs)
            if (stored.equals(p[0]) || stored.equals(p[1])) return t(p[0], p[1]);
        return stored;
    }

    // The PC agent answers in Bengali; show its known messages in the
    // chosen language. Anything unrecognised is shown as received.
    String translateAgentMessage(String msg) {
        if (msg == null || msg.isEmpty() || !I18n.isEnglish(this)) return msg;
        String[][] exact = {
            {"টোকেন ভুল। মোবাইলে সঠিক টোকেন দিন।",
             "Wrong Master password. Enter the correct Master password on the phone."},
            {"Master password ভুল। মোবাইলে সঠিক Master password দিন।",
             "Wrong Master password. Enter the correct Master password on the phone."},
            {"আপডেটের স্বাক্ষর মেলেনি, তাই বসানো হয়নি।",
             "The update signature did not verify, so it was not installed."},
            {"আপডেট বসানো যায়নি। আগের সংস্করণই চলছে।",
             "Could not install the update. The previous version is still running."},
            {"পুরনো সংস্করণে ফিরে যাওয়া যাবে না।",
             "Going back to an older version is not allowed."},
            {"আপডেট ইতিমধ্যে চলছে। কিছুক্ষণ অপেক্ষা করুন।",
             "An update is already running. Please wait a moment."},
            {"shutdown.exe চালানো যায়নি", "Could not run shutdown.exe"},
            {"কোনো সক্রিয় লগইন সেশন নেই", "No active logon session"},
            {"winlogon পাওয়া যায়নি", "winlogon not found"},
            {"ফাইলের নাম ঠিক নয়।", "The file name is not valid."},
            {"ফাইলটি পাওয়া যায়নি।", "The file was not found."},
            {"পথটি ঠিক নয়।", "The path is not valid."},
            {"ফোল্ডারটি পাওয়া যায়নি।", "The folder was not found."},
            {"এই ফোল্ডার খোলার অনুমতি নেই।",
             "There is no permission to open this folder."},
            {"ফোল্ডারটি খোলা যায়নি। আবার চেষ্টা করুন।",
             "The folder could not be opened. Please try again."},
            {"Downloads ফোল্ডারে ফাইল রাখা যায়নি।",
             "The file could not be saved to the Downloads folder."},
            {"ফাইলটি অনেক বড়। সর্বোচ্চ ২০০ MB পাঠানো যায়।",
             "The file is too large. Up to 200 MB can be sent."},
            {"ফাইল পুরোপুরি পৌঁছায়নি, আবার চেষ্টা করুন।",
             "The file did not arrive completely; please try again."},
            {"পাসওয়ার্ড দেওয়ার পরও লক আছে। PIN চালু আছে কি না, "
             + "আর সংরক্ষিত পাসওয়ার্ড ঠিক আছে কি না দেখুন।",
             "Still locked after entering the password. Check whether a PIN "
             + "is in use and the stored password is correct."},
        };
        for (String[] p : exact) if (msg.equals(p[0])) return p[1];
        String[][] prefix = {
            {"চালু আছে: ", "On: "},
            {"টেস্ট সিগন্যাল পৌঁছেছে: ", "Test signal received: "},
            {"আনলক ব্যর্থ: ", "Unlock failed: "},
            {"কাজ ব্যর্থ: ", "Action failed: "},
            {"লক করা হয়েছে: ", "Locked: "},
            {"স্লিপ মোডে পাঠানো হয়েছে: ", "Put to sleep: "},
            {"এখনই বন্ধ হচ্ছে: ", "Shutting down now: "},
            {"এখনই রিস্টার্ট হচ্ছে: ", "Restarting now: "},
            {"বন্ধ/রিস্টার্ট বাতিল করা হয়েছে: ", "Shutdown/restart cancelled: "},
            {"আগেই আনলক ছিল: ", "Already unlocked: "},
            {"আনলক হয়েছে: ", "Unlocked: "},
            {"কাজটি সম্পন্ন হয়নি (কোড ", "The action did not complete (code "},
            {"ফাইল পৌঁছেছে: ", "File received: "},
            {"ফাইল রাখা যায়নি: ", "Could not save the file: "},
        };
        for (String[] p : prefix)
            if (msg.startsWith(p[0]))
                return p[1] + translateAgentMessage(msg.substring(p[0].length()));
        return msg;
    }

    String confirmText(String action) {
        if (action.equals("sleep"))
            return t("পিসিটি স্লিপ মোডে পাঠাবেন? স্লিপে গেলে আবার চালু না হওয়া পর্যন্ত সাড়া দেবে না।", "Put this PC to sleep? It will not respond until it wakes again.");
        if (action.equals("restart"))
            return t("পিসিটি এখনই রিস্টার্ট করবেন? খোলা কাজ সেভ করা আছে কি না নিশ্চিত হোন।", "Restart this PC now? Make sure open work is saved.");
        if (action.equals("shutdown"))
            return t("পিসিটি এখনই বন্ধ করবেন? খোলা কাজ সেভ করা আছে কি না নিশ্চিত হোন।", "Shut down this PC now? Make sure open work is saved.");
        return null;
    }

    boolean ready() {
        if (token().isEmpty()) { toast(t("আগে Master password দিন", "Enter the Master password first")); return false; }
        if (currentPcs().isEmpty()) { toast(t("এই Wi-Fi-তে কোনো পিসি নেই, আগে পিসি খুঁজুন বা যোগ করুন", "No PCs on this Wi-Fi yet; find or add PCs first")); return false; }
        return true;
    }

    void confirmThen(final Pc pc, final String action) {
        String ct = confirmText(action);
        if (ct == null) { doAction(pc, action); return; }
        new TrackedBuilder(this)
                .setMessage(ct)
                .setPositiveButton(t("হ্যাঁ", "Yes"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) { doAction(pc, action); }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
    }

    void doAction(final Pc pc, final String action) {
        if (token().isEmpty()) { toast(t("আগে Master password দিন", "Enter the Master password first")); return; }
        if (pc.job != null) { toast(t("এই পিসিতে একটি কাজ চলছে", "An action is already running on this PC")); return; }
        final Job j = startJob(pc, action);
        pc.msg = label(action) + t(" পাঠানো হচ্ছে...", " is being sent...");
        render();
        pool.execute(new Runnable() {
            public void run() {
                Result r = httpPost(pc.ip, "/" + action, action.equals("unlock") ? 30000 : 15000, j);
                if (j.cancelled) return;
                applyResult(pc, r);
                if (r.ok && (action.equals("shutdown") || action.equals("sleep"))) {
                    pc.status = 2;
                    pc.msg = action.equals("shutdown") ? t("বন্ধ করা হয়েছে", "Shut down") : t("স্লিপে পাঠানো হয়েছে", "Put to sleep");
                }
                endJob(pc, j);
                logAction(pc.name, action, r.ok, pc.msg);
                toast(pc.name + ": " + (r.ok ? label(action) + t(" সফল", " succeeded") : r.message));
                render();
            }
        });
    }

    void startRefreshSpin() { }

    void stopRefreshSpin() { }

    void singleRefreshSpin() { }

    void refreshAll() { refreshAll(null); }

    // Auto-checks every PC on this Wi-Fi (status + agent version).
    // Runs on app open, on resume, every 30 seconds, and on manual
    // refresh, so an old agent surfaces its update state by itself.
    void refreshAll(final Runnable done) {
        fetchLatestAgentVersion(false, null);
        List<Pc> targets = currentPcs();
        if (targets.isEmpty() || token().isEmpty()) {
            hidePullIndicator();
            singleRefreshSpin();
            if (done != null) ui.post(done);
            return;
        }
        refreshPending.set(targets.size());
        startRefreshSpin();
        for (final Pc pc : targets) {
            refreshOne(pc, new Runnable() {
                public void run() {
                    if (refreshPending.decrementAndGet() <= 0) {
                        stopRefreshSpin();
                        render();
                        if (done != null) done.run();
                    }
                }
            });
        }
    }

    // One-line result of an update check, for toast + dialog.
    String updateCheckSummary() {
        List<Pc> current = currentPcs();
        if (token().isEmpty())
            return t("Master password দেওয়া নেই, তাই যাচাই করা যায়নি। আগে Master password দিন।",
                    "No Master password is set, so the check could not run. Enter the Master password first.");
        if (current.isEmpty())
            return t("এই Wi-Fi-তে কোনো পিসি যুক্ত নেই।",
                    "No PCs are added on this Wi-Fi.");
        int need = 0, ready = 0, offline = 0, wrongToken = 0, unknown = 0;
        for (Pc pc : current) {
            if (pc.status == 4) wrongToken++;
            else if (pc.status != 1) offline++;
            else if (needsAgentUpdate(pc)) {
                need++;
                if (safeToUpdateFromApp(pc)) ready++;
            } else if (pc.agentVersion.isEmpty()) unknown++;
        }
        StringBuilder sb = new StringBuilder();
        if (need > 0) {
            sb.append(need).append(t("টি পিসিতে আপডেট আছে", " PC(s) have an update"));
            if (ready > 0) sb.append(t(" (", " (")).append(ready)
                    .append(t("টিতে অ্যাপ থেকে পাঠানো যাবে)", " can be updated from the app)"));
            if (need > ready) sb.append(t(", বাকিগুলোতে একবার LabControlSetup.exe লাগবে",
                    ", the rest need LabControlSetup.exe once"));
            sb.append("।");
        } else if (offline == 0 && wrongToken == 0 && unknown == 0) {
            sb.append(t("সব পিসি হালনাগাদ আছে (এজেন্ট ",
                    "All PCs are up to date (agent "))
              .append(targetAgentVersion()).append(")।");
        }
        if (offline > 0) {
            if (sb.length() > 0) sb.append(" ");
            sb.append(offline).append(t("টি পিসি সাড়া দেয়নি (বন্ধ বা নেটওয়ার্কে নেই)।",
                    " PC(s) did not respond (off or not on the network)."));
        }
        if (wrongToken > 0) {
            if (sb.length() > 0) sb.append(" ");
            sb.append(wrongToken).append(t("টি পিসিতে Master password মেলেনি।",
                    " PC(s) rejected the Master password."));
        }
        if (unknown > 0 && need == 0) {
            if (sb.length() > 0) sb.append(" ");
            sb.append(t("কিছু পিসির সংস্করণ জানা যায়নি, পিসি চালু করে আবার যাচাই করুন।",
                    "Some PC versions could not be read; turn them on and check again."));
        }
        return sb.toString();
    }

    void checkUpdatesAndReport(final Runnable after) {
        toast(t("পিসিগুলো যাচাই করা হচ্ছে...", "Checking the PCs..."));
        final java.util.concurrent.atomic.AtomicInteger pending =
                new java.util.concurrent.atomic.AtomicInteger(2);
        final Runnable step = new Runnable() {
            public void run() {
                if (pending.decrementAndGet() <= 0) {
                    render();
                    toast(updateCheckSummary());
                    if (after != null) after.run();
                }
            }
        };
        fetchLatestAgentVersion(true, step);
        refreshAll(step);
    }

    void refreshOne(final Pc pc) { refreshOne(pc, null); }

    void refreshOne(final Pc pc, final Runnable done) {
        if (token().isEmpty()) { if (done != null) done.run(); return; }
        pool.execute(new Runnable() {
            public void run() {
                try {
                    if (pc.job == null) {
                        Result r = httpPost(pc.ip, "/status", 3000);
                        applyResult(pc, r);
                        render();
                    }
                } finally {
                    if (done != null) ui.post(done);
                }
            }
        });
    }

    void applyResult(Pc pc, Result r) {
        if (r.reachable) {
            pc.status = r.authFail ? 4 : 1;
            pc.lastSeen = System.currentTimeMillis();
            pc.locked = r.locked;
            if (!r.authFail && r.agentVersionPresent && !r.agentVersion.isEmpty()) {
                pc.agentVersion = r.agentVersion;
                pc.agentNoVersion = false;
            } else if (!r.authFail) {
                // Answered but reported no agent version: a very old
                // agent (before version reporting). Clear any stale
                // saved version so the update state is not hidden.
                pc.agentVersion = "";
                pc.agentNoVersion = true;
            }
            if (!r.mac.isEmpty() && !r.mac.equals(pc.mac)) pc.mac = r.mac;
            if (!r.pcName.isEmpty() && pc.name.equals(pc.ip)) pc.name = r.pcName;
            pc.msg = r.message;
            save();
        } else {
            pc.status = 2;
            pc.locked = null;
            pc.msg = t("সাড়া পাওয়া যাচ্ছে না (বন্ধ বা নেটওয়ার্কে নেই)", "No response (off or not on the network)");
        }
    }

    Result httpPost(String ip, String path, int timeoutMs) {
        return httpPost(ip, path, timeoutMs, null);
    }

    Result httpPost(String ip, String path, int timeoutMs, Job job) {
        Result r = new Result();
        if (job != null && job.cancelled) { r.message = t("বাতিল করা হয়েছে", "Cancelled"); return r; }
        HttpURLConnection conn = null;
        try {
            URL url = new URL("http://" + ip + ":" + PORT + path);
            conn = (HttpURLConnection) url.openConnection();
            if (job != null) job.conn = conn;
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(timeoutMs);
            conn.setReadTimeout(timeoutMs);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json");
            JSONObject body = new JSONObject();
            body.put("token", token());
            byte[] bytes = body.toString().getBytes(Charset.forName("UTF-8"));
            OutputStream os = conn.getOutputStream();
            os.write(bytes);
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream() : conn.getInputStream();
            StringBuilder sb = new StringBuilder();
            if (is != null) {
                BufferedReader br = new BufferedReader(
                        new InputStreamReader(is, Charset.forName("UTF-8")));
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
                br.close();
            }
            JSONObject o;
            try {
                o = new JSONObject(sb.toString());
            } catch (Exception badBody) {
                if (code != 401) throw badBody;
                o = new JSONObject();   // agent answered 401 without JSON
            }
            r.reachable = true;
            r.authFail = code == 401;
            r.ok = o.optBoolean("ok", false);
            r.message = translateAgentMessage(o.optString("message", ""));
            r.pcName = o.optString("pc", "");
            r.agentVersionPresent = o.has("agent");
            r.agentVersion = o.optString("agent", "");
            String mac = normalizeMac(o.optString("mac", ""));
            r.mac = mac == null ? "" : mac;
            r.locked = o.has("locked") ? (Boolean) o.optBoolean("locked", false) : null;
        } catch (Exception e) {
            r.reachable = false;
            r.ok = false;
            boolean cancelled = job != null && job.cancelled;
            r.message = cancelled ? t("বাতিল করা হয়েছে", "Cancelled") : t("সাড়া পাওয়া যাচ্ছে না", "No response");
        } finally {
            if (conn != null) conn.disconnect();
        }
        return r;
    }


    // ---------- file sharing ----------
    // Sending a file saves it into the PC user's Downloads folder.
    // Browsing shows every drive, folder and file on the PC; a file
    // can be downloaded to the phone. There is no delete option.
    // The agent checks the same token on every file request.

    static class RemoteFile {
        String name; long size; long modified;
        boolean dir; String path; // absolute path, e.g. C:/Users/Public
    }

    // Same cleaning the agent applies, done here too so the name shown
    // on the phone matches the name saved on the PC.
    static String sanitizeFileName(String name) {
        if (name == null) return "file";
        int slash = Math.max(name.lastIndexOf('/'), name.lastIndexOf('\\'));
        if (slash >= 0) name = name.substring(slash + 1);
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < name.trim().length(); i++) {
            char ch = name.trim().charAt(i);
            if (ch == '/' || ch == '\\' || ch == ':' || ch == '*' ||
                    ch == '?' || ch == '"' || ch == '<' || ch == '>' ||
                    ch == '|' || ch < 32)
                sb.append('_');
            else
                sb.append(ch);
        }
        String clean = sb.toString().trim();
        while (clean.endsWith(".") || clean.endsWith(" "))
            clean = clean.substring(0, clean.length() - 1);
        if (clean.isEmpty() || clean.equals(".") || clean.equals(".."))
            return "file";
        if (clean.length() > 180) {
            String ext = "";
            int d = clean.lastIndexOf('.');
            if (d > 0 && clean.length() - d <= 21) ext = clean.substring(d);
            clean = clean.substring(0, 180 - ext.length()).trim() + ext;
        }
        return clean;
    }

    interface ProgressCb { void onProgress(long done, long total); }

    String formatSize(long bytes) {
        if (bytes < 1024) return bytes + " B";
        if (bytes < 1024 * 1024)
            return String.format(Locale.US, "%.1f KB", bytes / 1024.0);
        if (bytes < 1024L * 1024 * 1024)
            return String.format(Locale.US, "%.1f MB", bytes / 1048576.0);
        return String.format(Locale.US, "%.2f GB", bytes / 1073741824.0);
    }

    JSONObject fileJsonPost(Pc pc, String path, String name) throws Exception {
        return fileJsonPost(pc, path, name, null);
    }

    JSONObject fileJsonPost(Pc pc, String path, String name, String dirPath)
            throws Exception {
        HttpURLConnection conn = (HttpURLConnection) new URL(
                "http://" + pc.ip + ":" + PORT + path).openConnection();
        try {
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(15000);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/json");
            conn.setRequestProperty("Connection", "close");
            JSONObject body = new JSONObject();
            body.put("token", token());
            if (name != null) body.put("name", name);
            if (dirPath != null) body.put("path", dirPath);
            byte[] bytes = body.toString().getBytes(Charset.forName("UTF-8"));
            conn.setFixedLengthStreamingMode(bytes.length);
            OutputStream os = conn.getOutputStream();
            os.write(bytes);
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream()
                    : conn.getInputStream();
            StringBuilder sb = new StringBuilder();
            if (is != null) {
                BufferedReader br = new BufferedReader(
                        new InputStreamReader(is, Charset.forName("UTF-8")));
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
                br.close();
            }
            JSONObject o;
            try {
                o = new JSONObject(sb.toString());
            } catch (Exception parseError) {
                // Old agents answer file paths with plain-text 404.
                o = new JSONObject();
                o.put("ok", false);
                o.put("message", t(
                        "পিসিতে পুরনো এজেন্ট চলছে। পিসিতে নতুন LabControlSetup.exe চালান।",
                        "An older agent is running on the PC. Run the new LabControlSetup.exe on the PC."));
            }
            o.put("_code", code);
            return o;
        } finally {
            conn.disconnect();
        }
    }

    void filesDialog(final Pc pc) {
        if (token().isEmpty()) {
            toast(t("আগে Master password দিন", "Enter the Master password first"));
            return;
        }
        LinearLayout box = dialogBox();
        final TextView status = text(t("তালিকা আনা হচ্ছে...", "Loading the list..."),
                13, MUTED, false);
        box.addView(status);
        final ProgressBar bar = new ProgressBar(this, null,
                android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(0);
        bar.setVisibility(View.GONE);
        box.addView(bar, lpTop(-1, -2, 0, 8));
        final ScrollView scroll = new ScrollView(this);
        final LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(list);
        box.addView(scroll, lpTop(-1, dialogScrollHeight(380), 0, 10));
        final TextView folderNote = text(t(
                "পিসির সব ড্রাইভ ও ফোল্ডার দেখা যাবে। ফাইল চাপলে ফোনের Downloads ফোল্ডারে আসবে। ফোন থেকে পাঠানো ফাইল পিসির Downloads ফোল্ডারে যাবে।",
                "All drives and folders on the PC are shown. Tap a file to bring it to the phone's Downloads folder. Files sent from the phone go to the PC's Downloads folder."),
                12, MUTED, false);
        box.addView(folderNote, lpTop(-1, -2, 0, 8));
        final Runnable[] loadRefHolder = new Runnable[1];
        final AlertDialog dlg = new TrackedBuilder(this)
                .setTitle(pc.name + t(" — ফাইল", " — Files"))
                .setView(box)
                .create();
        LinearLayout btnRow = new LinearLayout(this);
        btnRow.setOrientation(LinearLayout.HORIZONTAL);
        String upLabel = t("ফাইল পাঠান", "Send a file");
        String refLabel = t("রিফ্রেশ", "Refresh");
        String closeLabel = t("বন্ধ করুন", "Close");
        Button up = filledButton(upLabel, 0);
        Button ref = neutralButton(refLabel, 0);
        Button close = neutralButton(closeLabel, 0);
        Button[] btns = {up, ref, close};
        for (Button b : btns) {
            b.setTextSize(12);
            b.setSingleLine(true);
            b.setPadding(dp(4), 0, dp(4), 0);
        }
        final Runnable[] loadRef = loadRefHolder;
        final String[] currentPath = new String[]{""};
        up.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                pickFileFor(pc, new Runnable() {
                    public void run() { if (loadRef[0] != null) loadRef[0].run(); }
                });
            }
        });
        ref.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { if (loadRef[0] != null) loadRef[0].run(); }
        });
        close.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { dismissSafe(dlg); }
        });
        btnRow.addView(up, lp(0, ROW, 120));
        LinearLayout.LayoutParams bp1 = lp(0, ROW, 100);
        bp1.leftMargin = dp(6);
        btnRow.addView(ref, bp1);
        LinearLayout.LayoutParams bp2 = lp(0, ROW, 90);
        bp2.leftMargin = dp(6);
        btnRow.addView(close, bp2);
        LinearLayout.LayoutParams brp = lpTop(-1, -2, 0, 12);
        brp.bottomMargin = dp(4);
        box.setPadding(dp(20), dp(6), dp(20), dp(18));
        box.addView(btnRow, brp);
        dlg.show();
        fitButtonRow(btns, new String[]{upLabel, refLabel, closeLabel}, 12f);
        trackDialog(dlg);

        loadRef[0] = new Runnable() {
            public void run() {
                status.setText(t("তালিকা আনা হচ্ছে...", "Loading the list..."));
                pool.execute(new Runnable() {
                    public void run() {
                        final List<RemoteFile> files = new ArrayList<RemoteFile>();
                        String error = null;
                        boolean truncated = false;
                        try {
                            JSONObject o = fileJsonPost(pc, "/files/list",
                                    null, currentPath[0]);
                            if (!o.optBoolean("ok", false)) {
                                error = translateAgentMessage(o.optString("message", ""));
                            } else if (o.optJSONArray("files") == null) {
                                error = t("পিসিতে পুরনো এজেন্ট চলছে। পিসিতে নতুন LabControlSetup.exe চালান।",
                                        "An older agent is running on the PC. Run the new LabControlSetup.exe on the PC.");
                            } else {
                                truncated = o.optBoolean("truncated", false);
                                JSONArray arr = o.optJSONArray("files");
                                if (arr != null) {
                                    for (int i = 0; i < arr.length(); i++) {
                                        JSONObject f = arr.getJSONObject(i);
                                        RemoteFile rf = new RemoteFile();
                                        rf.name = f.optString("name", "");
                                        rf.size = f.optLong("size", 0);
                                        rf.modified = f.optLong("modified", 0);
                                        rf.dir = f.optBoolean("dir", false);
                                        rf.path = f.optString("path", rf.name);
                                        files.add(rf);
                                    }
                                }
                            }
                        } catch (Exception e) {
                            error = t("পিসি সাড়া দিচ্ছে না। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন। পুরনো এজেন্ট হলে পিসিতে নতুন LabControlSetup.exe চালাতে হবে।",
                                    "The PC is not responding. Check it is on and on the same Wi-Fi. With an older agent, run the new LabControlSetup.exe on the PC.");
                        }
                        final String err = error;
                        final boolean listTruncated = truncated;
                        ui.post(new Runnable() {
                            public void run() {
                                if (!dlg.isShowing()) return;
                                list.removeAllViews();
                                if (err != null && !err.isEmpty()) {
                                    status.setText(err);
                                    return;
                                }
                                status.setText(files.isEmpty()
                                        ? t("এখানে কিছু নেই।",
                                            "Nothing here.")
                                        : files.size() + t("টি আইটেম", " item(s)")
                                                + (listTruncated
                                                    ? t(" (প্রথম ১০০০টি দেখানো হচ্ছে)",
                                                        " (showing the first 1000)")
                                                    : ""));
                                SimpleDateFormat fmt = new SimpleDateFormat(
                                        "dd/MM/yyyy  HH:mm", Locale.US);
                                if (!currentPath[0].isEmpty()) {
                                    status.setText(currentPath[0] + "  •  "
                                            + status.getText());
                                    LinearLayout back = new LinearLayout(
                                            MainActivity.this);
                                    back.setOrientation(LinearLayout.HORIZONTAL);
                                    back.setGravity(Gravity.CENTER_VERTICAL);
                                    back.setPadding(dp(10), dp(10), dp(6), dp(10));
                                    back.setBackground(ripple(rounded(
                                            NEUTRAL_SOFT, 12)));
                                    back.setLayoutParams(lpTop(-1, -2, 0, 0));
                                    back.addView(text(t("← উপরে যান", "← Go up"),
                                            13, ACCENT, true), lp(0, -2, 1));
                                    back.setOnClickListener(
                                            new View.OnClickListener() {
                                        public void onClick(View v) {
                                            String cur = currentPath[0];
                                            if (cur.length() <= 3) {
                                                // Drive root: back to drives.
                                                currentPath[0] = "";
                                            } else {
                                                int sl = cur.lastIndexOf('/');
                                                currentPath[0] = sl <= 2
                                                        ? cur.substring(0, 3)
                                                        : cur.substring(0, sl);
                                            }
                                            if (loadRef[0] != null)
                                                loadRef[0].run();
                                        }
                                    });
                                    list.addView(back);
                                }
                                for (int i = 0; i < files.size(); i++) {
                                    final RemoteFile rf = files.get(i);
                                    LinearLayout row = new LinearLayout(MainActivity.this);
                                    row.setOrientation(LinearLayout.HORIZONTAL);
                                    row.setGravity(Gravity.CENTER_VERTICAL);
                                    row.setPadding(dp(10), dp(8), dp(6), dp(8));
                                    row.setBackground(ripple(rounded(NEUTRAL_SOFT, 12)));
                                    row.setLayoutParams(lpTop(-1, -2, 0, i == 0 ? 0 : 5));
                                    ImageView fic = new ImageView(
                                            MainActivity.this);
                                    fic.setImageDrawable(icon(rf.dir
                                            ? R.drawable.ic_folder
                                            : R.drawable.ic_file, ACCENT, 22));
                                    row.addView(fic, lp(dp(30), dp(30), 0));
                                    LinearLayout texts = new LinearLayout(MainActivity.this);
                                    texts.setOrientation(LinearLayout.VERTICAL);
                                    texts.addView(text(rf.name, 13, INK, true), lp(-1, -2, 0));
                                    String sub = rf.dir
                                            ? t("ফোল্ডার", "Folder")
                                            : formatSize(rf.size);
                                    if (rf.modified > 0)
                                        sub += "  •  " + fmt.format(
                                                new Date(rf.modified));
                                    texts.addView(text(sub, 12, MUTED, false),
                                            lpTop(-1, -2, 0, 2));
                                    LinearLayout.LayoutParams textLp =
                                            lp(0, -2, 1);
                                    textLp.leftMargin = dp(12);
                                    row.addView(texts, textLp);
                                    if (rf.dir) {
                                        row.setOnClickListener(
                                                new View.OnClickListener() {
                                            public void onClick(View v) {
                                                currentPath[0] = rf.path;
                                                if (loadRef[0] != null)
                                                    loadRef[0].run();
                                            }
                                        });
                                        list.addView(row);
                                        continue;
                                    }
                                    ImageButton dl = iconButton(R.drawable.ic_download,
                                            t("ফোনে আনুন", "Bring to phone"));
                                    dl.setOnClickListener(new View.OnClickListener() {
                                        public void onClick(View v) {
                                            downloadFile(pc, rf, status, bar);
                                        }
                                    });
                                    row.addView(dl, lp(TOUCH, TOUCH, 0));
                                    row.setOnClickListener(new View.OnClickListener() {
                                        public void onClick(View v) {
                                            downloadFile(pc, rf, status, bar);
                                        }
                                    });
                                    list.addView(row);
                                }
                            }
                        });
                    }
                });
            }
        };
        loadRef[0].run();
    }

    void downloadFile(final Pc pc, final RemoteFile rf,
            final TextView status, final ProgressBar bar) {
        status.setText(t("আনা হচ্ছে: ", "Bringing: ") + rf.name);
        bar.setVisibility(View.VISIBLE);
        bar.setProgress(0);
        pool.execute(new Runnable() {
            public void run() {
                boolean ok = false;
                String msg;
                HttpURLConnection conn = null;
                InputStream inRef = null;
                OutputStream outRef = null;
                android.net.Uri partialUriRef = null;
                java.io.File partialFileRef = null;
                try {
                    conn = (HttpURLConnection) new URL("http://" + pc.ip + ":"
                            + PORT + "/files/download").openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(5000);
                    conn.setReadTimeout(120000);
                    conn.setDoOutput(true);
                    conn.setRequestProperty("Content-Type", "application/json");
                    conn.setRequestProperty("Connection", "close");
                    JSONObject body = new JSONObject();
                    body.put("token", token());
                    body.put("name", rf.path);
                    byte[] bodyBytes = body.toString()
                            .getBytes(Charset.forName("UTF-8"));
                    conn.setFixedLengthStreamingMode(bodyBytes.length);
                    OutputStream os = conn.getOutputStream();
                    os.write(bodyBytes);
                    os.close();
                    int code = conn.getResponseCode();
                    if (code != 200) {
                        InputStream es = conn.getErrorStream();
                        StringBuilder sb = new StringBuilder();
                        if (es != null) {
                            BufferedReader br = new BufferedReader(
                                    new InputStreamReader(es, Charset.forName("UTF-8")));
                            String line;
                            while ((line = br.readLine()) != null) sb.append(line);
                            br.close();
                        }
                        String m = "";
                        try {
                            m = translateAgentMessage(
                                    new JSONObject(sb.toString()).optString("message", ""));
                        } catch (Exception ignored) {}
                        throw new Exception(m.isEmpty()
                                ? t("ফাইল আনা যায়নি", "Could not bring the file") : m);
                    }
                    long total = conn.getContentLengthLong();
                    InputStream in = conn.getInputStream(); inRef = in;
                    String saveName = sanitizeFileName(rf.name);
                    OutputStream out = openDownloadsStream(saveName); outRef = out;
                    partialUriRef = lastDownloadsUri;
                    partialFileRef = lastDownloadsFile;
                    byte[] buf = new byte[65536];
                    long done = 0;
                    int n;
                    long lastUi = 0;
                    while ((n = in.read(buf)) > 0) {
                        out.write(buf, 0, n);
                        done += n;
                        long nowMs = System.currentTimeMillis();
                        if (nowMs - lastUi < 150) continue;
                        lastUi = nowMs;
                        final long d = done;
                        final long tt = total;
                        ui.post(new Runnable() {
                            public void run() {
                                if (tt > 0) bar.setProgress((int) (d * 100 / tt));
                                status.setText(t("আনা হচ্ছে: ", "Bringing: ") + rf.name
                                        + "  " + formatSize(d)
                                        + (tt > 0 ? " / " + formatSize(tt) : ""));
                            }
                        });
                    }
                    out.close();
                    in.close();
                    ok = true;
                    msg = t("ডাউনলোড হয়েছে: Downloads/", "Downloaded: Downloads/") + saveName;
                } catch (Exception e) {
                    try { if (outRef != null) outRef.close(); } catch (Exception ignored) {}
                    try { if (inRef != null) inRef.close(); } catch (Exception ignored) {}
                    if (partialUriRef != null) {
                        try { getContentResolver().delete(partialUriRef, null, null); }
                        catch (Exception ignored) {}
                    }
                    if (partialFileRef != null) {
                        try { partialFileRef.delete(); } catch (Exception ignored) {}
                    }
                    String m = e.getMessage();
                    msg = m == null || m.isEmpty() || m.length() > 120
                            ? t("ফাইল আনা যায়নি, পিসি চালু আছে কি না দেখুন",
                                "Could not bring the file; check the PC is on")
                            : m;
                } finally {
                    if (conn != null) conn.disconnect();
                }
                logAction(pc.name, "file_get", ok, rf.name);
                final String m = msg;
                ui.post(new Runnable() {
                    public void run() {
                        bar.setVisibility(View.GONE);
                        status.setText(m);
                        toast(m);
                    }
                });
            }
        });
    }

    OutputStream openDownloadsStream(String name) throws Exception {
        // The name comes from the PC: clean it before it touches any path.
        name = sanitizeFileName(name);
        String mime = "application/octet-stream";
        int dot = name.lastIndexOf('.');
        if (dot > 0) {
            String ext = name.substring(dot + 1).toLowerCase(Locale.US);
            String guessed = android.webkit.MimeTypeMap.getSingleton()
                    .getMimeTypeFromExtension(ext);
            if (guessed != null) mime = guessed;
        }
        if (Build.VERSION.SDK_INT >= 29) {
            android.content.ContentValues v = new android.content.ContentValues();
            v.put(android.provider.MediaStore.Downloads.DISPLAY_NAME, name);
            v.put(android.provider.MediaStore.Downloads.MIME_TYPE, mime);
            android.net.Uri uri = getContentResolver().insert(
                    android.provider.MediaStore.Downloads.EXTERNAL_CONTENT_URI, v);
            if (uri == null) throw new Exception(
                    t("Downloads ফোল্ডারে রাখা যায়নি", "Could not save to Downloads"));
            try {
                OutputStream out = getContentResolver().openOutputStream(uri);
                if (out == null) throw new Exception(
                        t("Downloads ফোল্ডারে রাখা যায়নি", "Could not save to Downloads"));
                return out;
            } catch (Exception e) {
                try { getContentResolver().delete(uri, null, null); }
                catch (Exception ignored) {}
                throw e;
            }
        }
        lastDownloadsUri = null;
        lastDownloadsFile = downloadsFile(name);
        return new java.io.FileOutputStream(lastDownloadsFile);
    }

    void pickFileFor(Pc pc, Runnable onDone) {
        List<Pc> one = new ArrayList<Pc>();
        if (pc != null) one.add(pc);
        pickFileForTargets(one, onDone);
    }

    // Send one chosen file to exactly these PCs (bulk select uses this).
    // It always lands in each PC user's Downloads folder.
    void pickFileForTargets(List<Pc> targets, Runnable onDone) {
        if (token().isEmpty()) {
            toast(t("আগে Master password দিন", "Enter the Master password first"));
            return;
        }
        if (targets == null || targets.isEmpty()) {
            toast(t("কোনো পিসি নির্বাচন করা হয়নি", "No PC selected"));
            return;
        }
        pendingUploadTargets = new ArrayList<Pc>(targets);
        pendingUploadDone = onDone;
        pickingFile = true;
        Intent i = new Intent(Intent.ACTION_OPEN_DOCUMENT);
        i.addCategory(Intent.CATEGORY_OPENABLE);
        i.setType("*/*");
        try {
            startActivityForResult(i, REQ_PICK_FILE);
        } catch (Exception e) {
            pickingFile = false;
            toast(t("ফাইল বেছে নেওয়ার অ্যাপ পাওয়া যায়নি",
                    "No file picker app found"));
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        pickingFile = false;
        if (requestCode != REQ_PICK_FILE || resultCode != RESULT_OK
                || data == null || data.getData() == null) return;
        final android.net.Uri uri = data.getData();
        String name = "file";
        long size = -1;
        android.database.Cursor c = null;
        try {
            c = getContentResolver().query(uri, null, null, null, null);
            if (c != null && c.moveToFirst()) {
                int ni = c.getColumnIndex(android.provider.OpenableColumns.DISPLAY_NAME);
                int si = c.getColumnIndex(android.provider.OpenableColumns.SIZE);
                if (ni >= 0 && !c.isNull(ni)) name = c.getString(ni);
                if (si >= 0 && !c.isNull(si)) size = c.getLong(si);
            }
        } catch (Exception ignored) {
        } finally { if (c != null) c.close(); }
        if (size > MAX_FILE_BYTES) {
            toast(t("ফাইলটি অনেক বড়। সর্বোচ্চ ২০০ MB পাঠানো যায়।",
                    "The file is too large. Up to 200 MB can be sent."));
            return;
        }
        final List<Pc> targets = pendingUploadTargets == null
                ? new ArrayList<Pc>()
                : new ArrayList<Pc>(pendingUploadTargets);
        final Runnable onDone = pendingUploadDone;
        pendingUploadTargets = null;
        pendingUploadDone = null;
        uploadToPcs(targets, uri, sanitizeFileName(name), onDone);
    }

    void uploadToPcs(final List<Pc> targets, final android.net.Uri uri,
            final String name, final Runnable onDone) {
        LinearLayout box = dialogBox();
        final TextView status = text(t("প্রস্তুত করা হচ্ছে...", "Preparing..."),
                14, INK, false);
        box.addView(status);
        final ProgressBar bar = new ProgressBar(this, null,
                android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(0);
        box.addView(bar, lpTop(-1, -2, 0, 10));
        final AlertDialog dlg = new TrackedBuilder(this)
                .setTitle(t("ফাইল পাঠানো", "Send file"))
                .setView(box)
                .setCancelable(false)
                .create();
        box.setPadding(dp(20), dp(6), dp(20), dp(18));
        dlg.show();
        trackDialog(dlg);
        fileUploadRunning = true;
        pool.execute(new Runnable() {
            public void run() {
                // Copy once to cache so the exact size is known and the
                // same file can go to several PCs.
                java.io.File tmp = new java.io.File(getCacheDir(),
                        "labcontrol-upload-" + System.nanoTime() + ".tmp");
                String error = null;
                long size = 0;
                InputStream in = null;
                java.io.FileOutputStream out = null;
                try {
                    in = getContentResolver().openInputStream(uri);
                    if (in == null) throw new Exception("open");
                    out = new java.io.FileOutputStream(tmp);
                    byte[] buf = new byte[65536];
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        out.write(buf, 0, n);
                        size += n;
                        if (size > MAX_FILE_BYTES) {
                            throw new Exception(t(
                                    "ফাইলটি অনেক বড়। সর্বোচ্চ ২০০ MB পাঠানো যায়।",
                                    "The file is too large. Up to 200 MB can be sent."));
                        }
                    }
                } catch (Exception e) {
                    error = e.getMessage() != null && e.getMessage().length() > 4
                            ? e.getMessage()
                            : t("ফাইলটি পড়া যায়নি", "Could not read the file");
                } finally {
                    try { if (out != null) out.close(); } catch (Exception ignored) {}
                    try { if (in != null) in.close(); } catch (Exception ignored) {}
                }
                int okCount = 0;
                final List<String> lines = new ArrayList<String>();
                if (error == null) {
                    for (int i = 0; i < targets.size(); i++) {
                        final Pc pc = targets.get(i);
                        final int idx = i;
                        ui.post(new Runnable() {
                            public void run() {
                                status.setText(pc.name + t("-এ পাঠানো হচ্ছে (",
                                        " — sending (") + (idx + 1) + "/"
                                        + targets.size() + "): " + name);
                                bar.setProgress(0);
                            }
                        });
                        String result = uploadOne(pc, tmp, name, size,
                                new ProgressCb() {
                                    public void onProgress(final long done,
                                            final long total) {
                                        ui.post(new Runnable() {
                                            public void run() {
                                                if (total > 0) bar.setProgress(
                                                        (int) (done * 100 / total));
                                            }
                                        });
                                    }
                                });
                        boolean ok = result == null
                                || result.startsWith("OK:");
                        if (ok) okCount++;
                        logAction(pc.name, "file_send", ok, name);
                        lines.add(pc.name + ": " + (ok
                                ? t("সফল", "Success")
                                        + (result != null
                                                && result.length() > 3
                                                ? "\n" + result.substring(3)
                                                : "")
                                : result));
                    }
                }
                try { tmp.delete(); } catch (Exception ignored) {}
                final String err = error;
                final int oks = okCount;
                ui.post(new Runnable() {
                    public void run() {
                        fileUploadRunning = false;
                        dismissSafe(dlg);
                        if (err != null) {
                            toast(err);
                        } else if (targets.size() == 1) {
                            toast(lines.get(0));
                        } else {
                            toast(oks + "/" + targets.size()
                                    + t("টি পিসিতে ফাইল পৌঁছেছে",
                                        " PCs received the file"));
                        }
                        if (onDone != null) onDone.run();
                    }
                });
            }
        });
    }

    // Returns null on success, otherwise a readable failure message.
    String uploadOne(Pc pc, java.io.File tmp, String name, long size,
            ProgressCb cb) {
        HttpURLConnection conn = null;
        try {
            String enc = java.net.URLEncoder.encode(name, "UTF-8")
                    .replace("+", "%20");
            conn = (HttpURLConnection) new URL("http://" + pc.ip + ":" + PORT
                    + "/files/upload?name=" + enc)
                    .openConnection();
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(120000);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type", "application/octet-stream");
            conn.setRequestProperty("X-LabControl-Token", token());
            conn.setRequestProperty("Connection", "close");
            conn.setFixedLengthStreamingMode(size);
            OutputStream os = conn.getOutputStream();
            java.io.FileInputStream in = new java.io.FileInputStream(tmp);
            byte[] buf = new byte[65536];
            long done = 0;
            int n;
            long lastCb = 0;
            try {
                while ((n = in.read(buf)) > 0) {
                    os.write(buf, 0, n);
                    done += n;
                    long nowMs = System.currentTimeMillis();
                    if (cb != null && (nowMs - lastCb >= 150 || done >= size)) {
                        lastCb = nowMs;
                        cb.onProgress(done, size);
                    }
                }
            } catch (java.io.IOException writeError) {
                // The PC may have rejected early (wrong token, too
                // large); its JSON error is more useful than the
                // write failure, so try to read it before giving up.
                try { in.close(); } catch (Exception ignored) {}
                try {
                    int errCode = conn.getResponseCode();
                    InputStream es = conn.getErrorStream();
                    if (es != null) {
                        StringBuilder esb = new StringBuilder();
                        BufferedReader ebr = new BufferedReader(
                                new InputStreamReader(es,
                                        Charset.forName("UTF-8")));
                        String eline;
                        while ((eline = ebr.readLine()) != null)
                            esb.append(eline);
                        ebr.close();
                        String m = translateAgentMessage(new JSONObject(
                                esb.toString()).optString("message", ""));
                        if (!m.isEmpty()) return m;
                    }
                    if (errCode == 401) return t(
                            "Master password ভুল। মোবাইলে সঠিক Master password দিন।",
                            "Wrong Master password. Enter the correct Master password on the phone.");
                } catch (Exception ignored) {}
                throw writeError;
            }
            in.close();
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream()
                    : conn.getInputStream();
            StringBuilder sb = new StringBuilder();
            if (is != null) {
                BufferedReader br = new BufferedReader(
                        new InputStreamReader(is, Charset.forName("UTF-8")));
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
                br.close();
            }
            JSONObject o;
            try {
                o = new JSONObject(sb.toString());
            } catch (Exception parseError) {
                return t("পিসির উত্তর বোঝা যায়নি (কোড ", "Unexpected reply from the PC (code ")
                        + code + t(")। পিসিতে নতুন LabControlSetup.exe চালানো হয়েছে কি না দেখুন।",
                        "). Check the new LabControlSetup.exe has been run on the PC.");
            }
            if (o.optBoolean("ok", false)) {
                String saved = o.optString("path", "");
                return saved.isEmpty() ? null : "OK:" + saved;
            }
            String m = translateAgentMessage(o.optString("message", ""));
            return m.isEmpty()
                    ? t("পাঠানো যায়নি (কোড ", "Could not send (code ") + code + ")"
                    : m;
        } catch (java.net.SocketTimeoutException e) {
            return t("সময় শেষ হয়ে গেছে। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন; পুরনো এজেন্ট হলে পিসিতে নতুন LabControlSetup.exe চালাতে হবে।",
                    "Timed out. Check the PC is on and on the same Wi-Fi; with an older agent, run the new LabControlSetup.exe on the PC.");
        } catch (java.net.ConnectException e) {
            return t("পিসিতে সংযোগ করা যায়নি। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন।",
                    "Could not connect to the PC. Check it is on and on the same Wi-Fi.");
        } catch (java.net.SocketException e) {
            return t("সংযোগ ছিন্ন হয়ে গেছে। আবার চেষ্টা করুন; বারবার হলে পিসিতে নতুন LabControlSetup.exe চালান।",
                    "The connection was lost. Try again; if it keeps happening, run the new LabControlSetup.exe on the PC.");
        } catch (Exception e) {
            return t("ফাইল পাঠানো যায়নি। আবার চেষ্টা করুন।",
                    "Could not send the file. Please try again.");
        } finally {
            if (conn != null) conn.disconnect();
        }
    }


    // ---------- signed PC agent update ----------
    // The app downloads the new agent source and its RSA signature
    // from the project repository and posts both to each PC. The PC
    // verifies the signature against the public key built into the
    // agent before compiling or installing anything, keeps the old
    // agent as a backup, restarts its service into the new version,
    // and rolls back by itself if the new agent does not come up.
    // The update code runs on the PC, never on the phone; the app
    // only carries the signed package across the local network.

    static int compareVersions(String a, String b) {
        String[] pa = (a == null ? "" : a).split("\\.");
        String[] pb = (b == null ? "" : b).split("\\.");
        int n = Math.max(pa.length, pb.length);
        for (int i = 0; i < n; i++) {
            int va = 0, vb = 0;
            try { if (i < pa.length) va = Integer.parseInt(pa[i]); }
            catch (Exception ignored) {}
            try { if (i < pb.length) vb = Integer.parseInt(pb[i]); }
            catch (Exception ignored) {}
            if (va != vb) return va < vb ? -1 : 1;
        }
        return 0;
    }

    // Newest agent this app knows about: the bundled version, or a
    // newer one published in updates/latest.json. Never lower than
    // the bundled version, so a stale or rolled-back latest.json
    // cannot cause a downgrade offer.
    String targetAgentVersion() {
        String latest = latestAgentVersion;
        if (latest != null && !latest.isEmpty()
                && compareVersions(latest, BUNDLED_AGENT_VERSION) > 0)
            return latest;
        return BUNDLED_AGENT_VERSION;
    }

    static boolean validAgentVersion(String v) {
        if (v == null || !v.matches("[0-9]+\\.[0-9]+(\\.[0-9]+)?"))
            return false;
        for (String part : v.split("\\."))
            if (part.length() > 3) return false;
        return true;
    }

    // Reads updates/latest.json from the repository. Throttled to
    // once per 10 minutes unless forced (Check now). Offline or a
    // bad reply keeps the last known state; no false badge. The
    // version claim alone installs nothing: the PC verifies the
    // RSA signature of the downloaded agent before using it.
    void fetchLatestAgentVersion(final boolean force,
            final Runnable done) {
        long now = System.currentTimeMillis();
        if (!force && now - latestAgentCheckedAt < 10L * 60 * 1000) {
            if (done != null) ui.post(done);
            return;
        }
        if (latestAgentFetchRunning) {
            if (done != null) ui.post(done);
            return;
        }
        latestAgentFetchRunning = true;
        pool.execute(new Runnable() {
            public void run() {
                try {
                    byte[] data = downloadBytes(LATEST_AGENT_URL
                            + "?t=" + System.currentTimeMillis(), 16384);
                    JSONObject o = new JSONObject(
                            new String(data, Charset.forName("UTF-8")));
                    String v = o.optString("version", "").trim();
                    String src = o.optString("source", "").trim();
                    String sig = o.optString("signature", "").trim();
                    boolean pathsOk =
                            src.equals("updates/" + v + "/LabControlAgent.cs")
                            && sig.equals("updates/" + v
                                    + "/LabControlAgent.cs.sig");
                    if (validAgentVersion(v) && pathsOk
                            && compareVersions(v,
                                    BUNDLED_AGENT_VERSION) >= 0) {
                        latestAgentVersion = v;
                        latestAgentCheckedAt =
                                System.currentTimeMillis();
                        if (prefs != null) prefs.edit()
                                .putString("latest_agent_version", v)
                                .putLong("latest_agent_checked_at",
                                        latestAgentCheckedAt)
                                .apply();
                    }
                } catch (Exception ignored) {
                    // Offline: keep the last known version and badge.
                } finally {
                    latestAgentFetchRunning = false;
                    ui.post(new Runnable() {
                        public void run() {
                            render();
                            if (done != null) done.run();
                        }
                    });
                }
            }
        });
    }

    boolean needsAgentUpdate(Pc pc) {
        // A known older version counts even while the PC is offline
        // or not yet refreshed, so the update state does not vanish.
        if (pc.agentNoVersion) return true;
        return !pc.agentVersion.isEmpty()
                && compareVersions(pc.agentVersion,
                        targetAgentVersion()) < 0;
    }

    int updateAvailableCount() {
        // Only PCs on the current Wi-Fi, matching pcUpdateDialog() and
        // updateCheckSummary(). Counting every saved PC left the badge
        // showing for old PCs on other networks even when every PC here
        // was already up to date.
        int n = 0;
        for (Pc pc : currentPcs()) if (needsAgentUpdate(pc)) n++;
        return n;
    }

    void updateMenuBadge() {
        if (menuBadge == null) return;
        int n = updateAvailableCount();
        menuBadge.setText(String.valueOf(n));
        menuBadge.setVisibility(n > 0 ? View.VISIBLE : View.GONE);
    }

    // PCs that can receive the update right now.
    java.util.List<Pc> updatablePcs(java.util.List<Pc> current) {
        java.util.List<Pc> out = new ArrayList<Pc>();
        for (Pc pc : current)
            if (needsAgentUpdate(pc) && pc.status == 1
                    && safeToUpdateFromApp(pc)) out.add(pc);
        return out;
    }

    byte[] downloadBytes(String url, long maxBytes) throws Exception {
        HttpURLConnection conn = (HttpURLConnection)
                new URL(url).openConnection();
        try {
            conn.setConnectTimeout(10000);
            conn.setReadTimeout(30000);
            conn.setRequestProperty("Cache-Control", "no-cache");
            int code = conn.getResponseCode();
            if (code != 200) throw new Exception("http " + code);
            InputStream in = conn.getInputStream();
            java.io.ByteArrayOutputStream out =
                    new java.io.ByteArrayOutputStream();
            byte[] buf = new byte[65536];
            int n;
            while ((n = in.read(buf)) > 0) {
                out.write(buf, 0, n);
                if (out.size() > maxBytes)
                    throw new Exception("too large");
            }
            in.close();
            return out.toByteArray();
        } finally {
            conn.disconnect();
        }
    }

    // Version claimed inside the downloaded agent source, so the app
    // knows what to wait for after sending it.
    static String sourceAgentVersion(String source) {
        String needle = "AgentVersion = \"";
        int i = source.indexOf(needle);
        if (i < 0) return "";
        i += needle.length();
        int j = source.indexOf('"', i);
        if (j <= i || j - i > 20) return "";
        return source.substring(i, j);
    }

    // Always reachable from the menu, so the update state is visible
    // even when no update is showing (all up to date, PCs offline,
    // or versions not known yet).
    void pcUpdateDialog() {
        LinearLayout box = dialogBox();
        final TextView summary = text("", 14, INK, true);
        summary.setLineSpacing(0, 1.3f);
        box.addView(summary);
        final LinearLayout listBox = new LinearLayout(this);
        listBox.setOrientation(LinearLayout.VERTICAL);
        ScrollView listScroll = new ScrollView(this);
        listScroll.addView(listBox, new ViewGroup.LayoutParams(-1, -2));
        box.addView(listScroll, lp(-1, dialogScrollHeight(320), 0));
        final TextView result = text("", 13, ACCENT, true);
        result.setLineSpacing(0, 1.3f);
        result.setVisibility(View.GONE);
        box.addView(result, lpTop(-1, -2, 0, 14));
        final AlertDialog dlg = new TrackedBuilder(this)
                .setTitle(t("পিসি আপডেট", "PC update"))
                .setView(box)
                .create();
        LinearLayout btnRow = new LinearLayout(this);
        btnRow.setOrientation(LinearLayout.HORIZONTAL);
        final Button check = neutralButton(t("যাচাই করুন", "Check now"), R.drawable.ic_refresh);
        final Button all = filledButton(t("সব আপডেট করুন", "Update all"), R.drawable.ic_update);
        final Runnable[] fill = new Runnable[1];
        fill[0] = new Runnable() {
            public void run() {
                List<Pc> current = currentPcs();
                int need = 0, unknown = 0, newer = 0;
                for (Pc pc : current) {
                    if (needsAgentUpdate(pc)) need++;
                    else if (pc.agentVersion.isEmpty()) unknown++;
                    else if (compareVersions(pc.agentVersion,
                            targetAgentVersion()) > 0) newer++;
                }
                if (current.isEmpty())
                    summary.setText(t("এই Wi-Fi-তে কোনো পিসি যুক্ত নেই। পিসি যোগ করে যাচাই করুন।",
                            "No PCs are added on this Wi-Fi. Add a PC, then check again."));
                else if (need > 0)
                    summary.setText(need + t("টি পিসিতে আপডেট আছে (এজেন্ট ",
                            " PC(s) have an update (agent ")
                            + targetAgentVersion() + t(" দরকার)।", " needed)."));
                else if (unknown > 0)
                    summary.setText(t("কিছু পিসির এজেন্ট সংস্করণ জানা নেই। পিসি চালু করে যাচাই করুন।",
                            "Some PCs have an unknown agent version. Turn them on and check again."));
                else if (newer > 0)
                    summary.setText(t("পিসির এজেন্ট সর্বশেষ জানা সংস্করণের চেয়েও নতুন।",
                            "The PC agent is newer than the latest known version."));
                else
                    summary.setText(t("সব পিসি হালনাগাদ আছে (এজেন্ট ",
                            "All PCs are up to date (agent ")
                            + targetAgentVersion() + ")।");
                listBox.removeAllViews();
                for (Pc pc : current) {
                    String state;
                    if (pc.status == 4)
                        state = t("Master password মেলেনি", "Master password rejected");
                    else if (pc.agentNoVersion)
                        state = t("এজেন্ট অনেক পুরনো (সংস্করণ জানায় না) → ",
                                "very old agent (reports no version) → ")
                                + targetAgentVersion()
                                + t(", একবার LabControlSetup.exe লাগবে", ", needs LabControlSetup.exe once");
                    else if (pc.agentVersion.isEmpty())
                        state = t("সংস্করণ জানা নেই", "version unknown");
                    else if (needsAgentUpdate(pc))
                        state = t("এজেন্ট ", "agent ") + pc.agentVersion
                                + " → " + targetAgentVersion()
                                + (safeToUpdateFromApp(pc) ? ""
                                    : t(", একবার LabControlSetup.exe লাগবে", ", needs LabControlSetup.exe once"));
                    else
                        state = t("এজেন্ট ", "agent ") + pc.agentVersion
                                + t(" • হালনাগাদ", " • up to date");
                    if (pc.status == 2)
                        state += t(" • সাড়া দেয়নি", " • no response");
                    else if (pc.status != 1 && pc.status != 4)
                        state += t(" • অফলাইন", " • offline");
                    listBox.addView(text(pc.name + " — " + state, 13, MUTED, false),
                            lpTop(-1, -2, 0, 8));
                }
                all.setVisibility(updatablePcs(current).isEmpty()
                        ? View.GONE : View.VISIBLE);
            }
        };
        check.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                check.setEnabled(false);
                result.setVisibility(View.VISIBLE);
                result.setText(t("যাচাই করা হচ্ছে...", "Checking..."));
                checkUpdatesAndReport(new Runnable() {
                    public void run() {
                        check.setEnabled(true);
                        fill[0].run();
                        result.setVisibility(View.VISIBLE);
                        result.setText(updateCheckSummary());
                    }
                });
            }
        });
        all.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                List<Pc> ready = updatablePcs(currentPcs());
                dismissSafe(dlg);
                if (!ready.isEmpty()) updatePcs(ready);
            }
        });
        btnRow.addView(check, lp(0, ROW, 1));
        LinearLayout.LayoutParams ap = lp(0, ROW, 1);
        ap.leftMargin = dp(8);
        btnRow.addView(all, ap);
        box.addView(btnRow, lpTop(-1, -2, 0, 16));
        // Breathing room below the buttons.
        box.addView(gap(1), lp(-1, dp(14), 0));
        fill[0].run();
        dlg.show();
        trackDialog(dlg);
        // Auto-check as soon as the page opens, so the state shown
        // is fresh without pressing anything.
        refreshAll(new Runnable() {
            public void run() { if (dlg.isShowing()) fill[0].run(); }
        });
    }

    void updatePcs(final List<Pc> targets) {
        if (agentUpdateRunning) {
            toast(t("আপডেট ইতিমধ্যে চলছে। শেষ হওয়া পর্যন্ত অপেক্ষা করুন।",
                    "An update is already running. Please wait for it to finish."));
            return;
        }
        if (token().isEmpty()) {
            toast(t("আগে Master password দিন", "Enter the Master password first"));
            return;
        }
        final List<Pc> online = new ArrayList<Pc>();
        int newerCount = 0;
        int unsafeCount = 0;
        for (Pc pc : targets) if (pc.status == 1 && pc.job == null) {
            // Never send an older agent to a PC that already runs a
            // newer one; equal-version reinstall stays allowed.
            if (compareVersions(pc.agentVersion,
                    targetAgentVersion()) > 0) newerCount++;
            // Agents before 5.30 have the broken swap script;
            // updating them from the app can leave the PC silent.
            else if (!safeToUpdateFromApp(pc)
                    && needsAgentUpdate(pc)) unsafeCount++;
            else online.add(pc);
        }
        if (online.isEmpty() && unsafeCount > 0) {
            toast(t("এই পিসিগুলোর এজেন্ট অনেক পুরনো। একবার LabControlSetup.exe চালান, এরপর আপডেট অ্যাপ থেকেই যাবে।",
                    "These PCs run a very old agent. Run LabControlSetup.exe once; after that, updates come from the app."));
            return;
        }
        if (online.isEmpty() && newerCount > 0) {
            toast(t("পিসিগুলোতে ইতিমধ্যে সর্বশেষ জানা সংস্করণের চেয়ে নতুন এজেন্ট চলছে।",
                    "The PCs already run a newer agent than the latest known version."));
            return;
        }
        if (online.isEmpty()) {
            toast(t("পিসিগুলো অনলাইন নেই। পিসি চালু করে আবার চেষ্টা করুন।",
                    "The PCs are not online. Turn them on and try again."));
            return;
        }
        LinearLayout box = dialogBox();
        final TextView status = text(
                t("আপডেট ফাইল নামানো হচ্ছে...", "Downloading the update..."),
                14, INK, false);
        box.addView(status);
        final ProgressBar bar = new ProgressBar(this, null,
                android.R.attr.progressBarStyleHorizontal);
        bar.setMax(100);
        bar.setProgress(0);
        box.addView(bar, lpTop(-1, -2, 0, 10));
        final AlertDialog dlg = new TrackedBuilder(this)
                .setTitle(t("পিসি আপডেট", "PC update"))
                .setView(box)
                .setCancelable(false)
                .create();
        box.setPadding(dp(20), dp(6), dp(20), dp(18));
        dlg.show();
        trackDialog(dlg);
        agentUpdateRunning = true;
        pool.execute(new Runnable() {
            public void run() {
              try {
                byte[] source = null;
                String signature = "";
                String targetVersion = targetAgentVersion();
                String downloadError = null;
                try {
                    String bust = "?t=" + System.currentTimeMillis();
                    source = downloadBytes(agentSourceUrl(targetVersion) + bust,
                            2L * 1024 * 1024);
                    // The .sig file is base64; strip every whitespace
                    // character, because a newline inside an HTTP
                    // header value makes HttpURLConnection throw and
                    // the update never leaves the phone.
                    signature = new String(downloadBytes(
                            agentSignatureUrl(targetVersion) + bust, 8192),
                            Charset.forName("UTF-8"))
                            .replaceAll("\\s+", "");
                    String v = sourceAgentVersion(new String(source,
                            Charset.forName("UTF-8")));
                    if (!targetVersion.equals(v))
                        throw new Exception("version mismatch");
                    if (source.length == 0 || signature.isEmpty())
                        throw new Exception("empty");
                } catch (Exception e) {
                    String why = e.getMessage() == null ? ""
                            : " (" + e.getMessage() + ")";
                    downloadError = t(
                            "আপডেট ফাইল নামানো যায়নি। ফোনে ইন্টারনেট আছে কি না দেখুন।",
                            "Could not download the update. Check the phone has internet.")
                            + why;
                }
                int okCount = 0;
                final List<String> lines = new ArrayList<String>();
                if (downloadError == null) {
                    for (int i = 0; i < online.size(); i++) {
                        final Pc pc = online.get(i);
                        final int idx = i;
                        final String tv = targetVersion;
                        ui.post(new Runnable() {
                            public void run() {
                                status.setText(pc.name
                                        + t("-এ আপডেট পাঠানো হচ্ছে (",
                                                " — sending update (")
                                        + (idx + 1) + "/" + online.size()
                                        + ") → " + tv);
                                bar.setProgress(0);
                            }
                        });
                        String result = updateOne(pc, source, signature,
                                targetVersion, new ProgressCb() {
                            public void onProgress(final long done,
                                    final long total) {
                                ui.post(new Runnable() {
                                    public void run() {
                                        if (total > 0) bar.setProgress(
                                                (int) (done * 100 / total));
                                    }
                                });
                            }
                        }, status);
                        boolean ok = result == null;
                        if (ok) okCount++;
                        logAction(pc.name, "agent_update", ok,
                                targetVersion);
                        lines.add(pc.name + ": " + (ok
                                ? t("সফল", "Success") : result));
                        // Strictly one PC at a time, each confirmed
                        // answering before the next. Stop at the
                        // first failure so one bad PC cannot take
                        // the rest down with it.
                        if (!ok) {
                            if (i + 1 < online.size()) lines.add(t(
                                    "বাকি পিসিতে আপডেট পাঠানো হয়নি।",
                                    "The remaining PCs were not updated."));
                            break;
                        }
                    }
                }
                final String err = downloadError;
                final int oks = okCount;
                final String tv = targetVersion;
                ui.post(new Runnable() {
                    public void run() {
                        dismissSafe(dlg);
                        if (err != null) {
                            toast(err);
                        } else if (online.size() == 1) {
                            toast(oks == 1
                                    ? t("পিসি আপডেট হয়ে গেছে: ",
                                            "PC updated: ") + tv
                                    : lines.get(0));
                        } else {
                            StringBuilder sb = new StringBuilder();
                            sb.append(oks).append("/").append(online.size())
                                    .append(t("টি পিসি আপডেট হয়েছে",
                                            " PCs updated"));
                            for (String ln : lines)
                                sb.append("\n").append(ln);
                            toast(sb.toString());
                        }
                        refreshAll();
                    }
                });
              } finally { agentUpdateRunning = false; }
            }
        });
    }

    // Sends the signed package to one PC, then polls its status
    // until it answers with the new agent version. Returns null on
    // success, otherwise a readable failure message.
    String updateOne(final Pc pc, byte[] source, String signature,
            final String targetVersion, ProgressCb cb,
            final TextView status) {
        // Live elapsed-time ticker: compiling on the PC and the
        // restart wait can take minutes, and a frozen "please
        // wait" looked stuck (reported 2027-01-01). The user
        // must not run the PC installer or switch the PC off
        // during this window - the two would fight over the
        // service and can leave it stopped.
        final long startedAt = System.currentTimeMillis();
        // Set by updateOneInner when the update has been sent and
        // accepted and the wait for the new agent to answer begins.
        // If that wait passes 60 s with no new version answering,
        // the ticker switches to a clearer still-waiting message so
        // the full 150 s wait does not look stuck. It is only a
        // status note, not a failure: the wait and its final
        // verdict below are unchanged.
        final AtomicLong waitSince = new AtomicLong(0);
        final AtomicBoolean tickerOn = new AtomicBoolean(true);
        Thread ticker = new Thread(new Runnable() {
            public void run() {
                while (tickerOn.get()) {
                    try { Thread.sleep(1000); }
                    catch (Exception ignored) {}
                    if (!tickerOn.get()) break;
                    final long now = System.currentTimeMillis();
                    final long secs = (now - startedAt) / 1000;
                    final long waitingSince = waitSince.get();
                    final boolean longWait = waitingSince > 0
                            && now - waitingSince >= 60000;
                    ui.post(new Runnable() {
                        public void run() {
                            if (!tickerOn.get() || !uiAlive()) return;
                            if (longWait) {
                                status.setText(pc.name + t(
                                        " আপডেটে সময় বেশি লাগছে, তবে এখনো চলছে — অপেক্ষা করুন... (",
                                        " update is taking longer than usual, but it is still in progress — please keep waiting... (")
                                        + secs + t(" সেকেন্ড) পিসির এজেন্ট রিস্টার্ট হতে পারে। installer চালাবেন না, পিসি বন্ধ করবেন না।",
                                                " s) The PC agent may be restarting. Do not run the PC installer or switch the PC off."));
                            } else {
                                status.setText(pc.name + t(
                                        " আপডেট হচ্ছে, অপেক্ষা করুন... (",
                                        " updating, please wait... (")
                                        + secs + t(" সেকেন্ড) পিসিতে installer চালাবেন না, পিসি বন্ধ করবেন না।",
                                                " s) Do not run the PC installer or switch the PC off."));
                            }
                        }
                    });
                }
            }
        });
        ticker.setDaemon(true);
        ticker.start();
        try {
            return updateOneInner(pc, source, signature,
                    targetVersion, cb, status, waitSince);
        } finally {
            tickerOn.set(false);
            ticker.interrupt();
        }
    }

    String updateOneInner(Pc pc, byte[] source, String signature,
            String targetVersion, ProgressCb cb,
            final TextView status, AtomicLong waitSince) {
        HttpURLConnection conn = null;
        try {
            conn = (HttpURLConnection) new URL("http://" + pc.ip + ":"
                    + PORT + "/agent/update").openConnection();
            conn.setRequestMethod("POST");
            conn.setConnectTimeout(5000);
            conn.setReadTimeout(180000);
            conn.setDoOutput(true);
            conn.setRequestProperty("Content-Type",
                    "application/octet-stream");
            conn.setRequestProperty("X-LabControl-Token", token());
            conn.setRequestProperty("X-LabControl-Signature", signature);
            conn.setRequestProperty("X-LabControl-Version",
                    targetVersion);
            conn.setRequestProperty("Connection", "close");
            conn.setFixedLengthStreamingMode(source.length);
            OutputStream os = conn.getOutputStream();
            int done = 0;
            long lastCb = 0;
            while (done < source.length) {
                int n = Math.min(65536, source.length - done);
                os.write(source, done, n);
                done += n;
                long nowMs = System.currentTimeMillis();
                if (cb != null && (nowMs - lastCb >= 150 || done >= source.length)) {
                    lastCb = nowMs;
                    cb.onProgress(done, source.length);
                }
            }
            os.close();
            int code = conn.getResponseCode();
            InputStream is = code >= 400 ? conn.getErrorStream()
                    : conn.getInputStream();
            StringBuilder sb = new StringBuilder();
            if (is != null) {
                BufferedReader br = new BufferedReader(
                        new InputStreamReader(is,
                                Charset.forName("UTF-8")));
                String line;
                while ((line = br.readLine()) != null) sb.append(line);
                br.close();
            }
            JSONObject o;
            try {
                o = new JSONObject(sb.toString());
            } catch (Exception parseError) {
                // An agent from before signed updates existed does
                // not know this path and answers plain-text 404.
                return t("এই পিসির এজেন্ট অনেক পুরনো। শেষবারের মতো পিসিতে নতুন LabControlSetup.exe চালান, এরপর থেকে আপডেট অ্যাপ থেকেই যাবে।",
                        "This PC's agent is too old. Run the new LabControlSetup.exe on the PC one last time; after that, updates will come from the app.");
            }
            if (!o.optBoolean("ok", false)) {
                String m = translateAgentMessage(
                        o.optString("message", ""));
                return m.isEmpty()
                        ? t("আপডেট বসানো যায়নি (কোড ",
                                "Could not install the update (code ")
                                + code + ")"
                        : m;
            }
        } catch (Exception e) {
            String why = e.getClass().getSimpleName()
                    + (e.getMessage() == null ? ""
                            : ": " + e.getMessage());
            if (e instanceof java.net.SocketTimeoutException)
                return t("পিসি সময়মতো সাড়া দেয়নি। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন।",
                        "The PC did not answer in time. Check it is on and on the same Wi-Fi.")
                        + " (" + why + ")";
            if (e instanceof java.net.ConnectException)
                return t("পিসির সঙ্গে সংযোগ হয়নি। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন।",
                        "Could not connect to the PC. Check it is on and on the same Wi-Fi.")
                        + " (" + why + ")";
            return t("আপডেট পাঠানো যায়নি: ",
                    "Could not send the update: ") + why;
        } finally {
            if (conn != null) conn.disconnect();
        }
        // Accepted: the PC restarts its agent into the new version.
        // Wait until it answers with that version.
        waitSince.set(System.currentTimeMillis());
        final String pcName = pc.name;
        ui.post(new Runnable() {
            public void run() {
                status.setText(pcName + t(
                        " আপডেট বসাচ্ছে, অপেক্ষা করুন...",
                        " is installing the update, please wait..."));
            }
        });
        // The PC verifies, swaps, waits for the new agent to listen,
        // and rolls back with retries if needed; that can take a
        // while, so wait generously before judging.
        long until = System.currentTimeMillis() + 150000;
        String answeredVersion = "";
        boolean sawDown = false;
        long oldSince = 0;
        while (System.currentTimeMillis() < until) {
            try { Thread.sleep(3000); } catch (Exception ignored) {}
            Result r = httpPost(pc.ip, "/status", 3000);
            if (!r.reachable) {
                // The agent went away: the swap/restart is in
                // flight, which is expected.
                sawDown = true;
                oldSince = 0;
                continue;
            }
            if (!r.authFail && !r.agentVersion.isEmpty()) {
                answeredVersion = r.agentVersion;
                pc.agentVersion = r.agentVersion;
                pc.status = 1;
                pc.lastSeen = System.currentTimeMillis();
                if (compareVersions(r.agentVersion,
                        targetVersion) >= 0) return null;
                // Old version answering again after the restart
                // gap means the PC rolled back. Confirm for
                // 30 s, then report instead of waiting the
                // full 150 s looking stuck.
                if (sawDown) {
                    if (oldSince == 0)
                        oldSince = System.currentTimeMillis();
                    else if (System.currentTimeMillis() - oldSince
                            >= 30000) break;
                }
            }
        }
        if (!answeredVersion.isEmpty())
            return t("আপডেট বসেনি, তবে আগের এজেন্ট (",
                    "The update did not install, but the previous agent (")
                    + answeredVersion
                    + t(") ঠিকমতো চলছে। পিসি ব্যবহার করা যাবে।",
                            ") is running fine. The PC is usable.");
        return t("পিসি নতুন সংস্করণে সাড়া দেয়নি। পিসি চালু আছে কি না দেখুন; আগের সংস্করণ নিজে ফিরে আসার কথা।",
                "The PC did not answer with the new version. Check it is on; the previous version should have restored itself.");
    }

    // ---------- Wake-on-LAN ----------

    void acquireMulticast() {
        try {
            if (multicastLock == null) {
                WifiManager wm = (WifiManager) getApplicationContext()
                        .getSystemService(Context.WIFI_SERVICE);
                multicastLock = wm.createMulticastLock("labcontrol");
                multicastLock.setReferenceCounted(false);
            }
            if (!multicastLock.isHeld()) multicastLock.acquire();
        } catch (Exception ignored) {}
    }

    void releaseMulticast() {
        try {
            if (multicastLock != null && multicastLock.isHeld()) multicastLock.release();
        } catch (Exception ignored) {}
    }

    byte[] macBytes(String mac) {
        String norm = normalizeMac(mac);
        if (norm == null || norm.isEmpty()) return null;
        String[] parts = norm.split(":");
        byte[] b = new byte[6];
        for (int i = 0; i < 6; i++) b[i] = (byte) Integer.parseInt(parts[i], 16);
        return b;
    }

    boolean sendWol(Pc pc) {
        byte[] mac = macBytes(pc.mac);
        if (mac == null) return false;
        byte[] packet = new byte[102];
        for (int i = 0; i < 6; i++) packet[i] = (byte) 0xFF;
        for (int i = 1; i <= 16; i++) System.arraycopy(mac, 0, packet, i * 6, 6);
        List<String> targets = new ArrayList<String>();
        targets.add("255.255.255.255");
        String bc = broadcastAddress();
        if (bc != null && !targets.contains(bc)) targets.add(bc);
        String pcBc = subnetBroadcast(pc.ip);
        if (pcBc != null && !targets.contains(pcBc)) targets.add(pcBc);
        acquireMulticast();
        DatagramSocket sock = null;
        boolean sent = false;
        try {
            sock = new DatagramSocket();
            sock.setBroadcast(true);
            for (int round = 0; round < 3; round++) {
                for (String t : targets) {
                    for (int port : new int[]{9, 7}) {
                        try {
                            sock.send(new DatagramPacket(packet, packet.length,
                                    InetAddress.getByName(t), port));
                            sent = true;
                        } catch (Exception ignored) {}
                    }
                }
                Thread.sleep(120);
            }
        } catch (Exception ignored) {
        } finally {
            if (sock != null) sock.close();
            releaseMulticast();
        }
        return sent;
    }

    // ---- jobs ----
    Job startJob(Pc pc, String action) {
        Job j = new Job(action);
        pc.job = j;
        beginWork();
        return j;
    }

    void endJob(Pc pc, Job j) {
        if (j != null && pc.job == j) pc.job = null;
        if (!busyAny()) endWork();
    }

    // Foreground service: only while at least one PC has a job running,
    // so a long wake/unlock still finishes if the screen turns off or the
    // app is backgrounded.
    void beginWork() {
        WorkService.uiWork.incrementAndGet();
        // Every job here starts from a tap in the (foreground) UI.
        // startForegroundService() + startForeground() in onStartCommand()
        // makes this a dataSync foreground service while the job runs.
        Intent i = new Intent(this, WorkService.class);
        i.putExtra("text", t("পিসিতে কাজ চলছে...", "Working on the PCs..."));
        try {
            startForegroundService(i);
        } catch (Exception ignored) {
            // best-effort: a job already in flight will keep running even if this fails
        }
    }

    void endWork() {
        if (WorkService.uiWork.get() > 0) WorkService.uiWork.decrementAndGet();
        if (!WorkService.anyWork()) {
            try { stopService(new Intent(this, WorkService.class)); } catch (Exception ignored) {}
        }
    }

    // Second tap on the running button: stop waiting and cut the live connection.
    void cancelPc(Pc pc) {
        Job j = pc.job;
        if (j == null) return;
        j.cancelled = true;
        HttpURLConnection c = j.conn;
        if (c != null) {
            try { c.disconnect(); } catch (Exception ignored) {}
        }
        pc.job = null;
        pc.status = 0;
        pc.msg = t("বাতিল করা হয়েছে। কাজটি পিসিতে আগেই পৌঁছে থাকতে পারে, অবস্থা যাচাই হচ্ছে।", "Cancelled. The command may already have reached the PC; checking its status.");
        logAction(pc.name, j.action, false, t("বাতিল", "Cancel"));
        toast(pc.name + t(": বাতিল করা হয়েছে", ": cancelled"));
        render();
        refreshOne(pc, null);
    }

    void cancelAction(String action) {
        for (Pc p : pcs) {
            if (p.job != null && p.job.action.equals(action)) cancelPc(p);
        }
    }

    boolean bulkRunning(String action) {
        for (Pc p : pcs) if (p.job != null && p.job.action.equals(action)) return true;
        return false;
    }

    void bulkClick(String action) {
        if (bulkRunning(action)) cancelAction(action);
        else groupAction(action);
    }

    void bulkWakeClick() {
        if (bulkRunning("wake")) cancelAction("wake");
        else wakeAllConfirm();
    }

    // ---- wake-on-LAN + unlock ----
    void wakeAndUnlockOne(final Pc pc) {
        if (pc.job != null) { toast(t("এই পিসিতে একটি কাজ চলছে", "An action is already running on this PC")); return; }
        final Job j = startJob(pc, "wake");
        pc.msg = t("অবস্থা যাচাই হচ্ছে...", "Checking status...");
        render();
        pool.execute(new Runnable() {
            public void run() {
                try {
                    Result r = httpPost(pc.ip, "/status", 2500, j);
                    if (j.cancelled) return;
                    if (r.reachable) {
                        applyResult(pc, r);
                        unlockBody(pc, j);
                        return;
                    }
                    if (pc.mac.isEmpty()) {
                        pc.status = 2;
                        pc.msg = t("বন্ধ আছে, কিন্তু MAC ঠিকানা নেই বলে অন করা যাচ্ছে না", "Off, but cannot be turned on because there is no MAC address");
                        toast(pc.name + t(": MAC ঠিকানা যোগ করুন", ": add the MAC address"));
                        return;
                    }
                    if (!sendWol(pc)) {
                        pc.status = 2;
                        pc.msg = t("অন করার সিগন্যাল পাঠানো যায়নি, Wi-Fi সংযোগ দেখুন", "Could not send the turn-on signal; check the Wi-Fi connection");
                        return;
                    }
                    if (j.cancelled) return;
                    pc.msg = t("অন করার সিগন্যাল পাঠানো হয়েছে, চালু হওয়ার অপেক্ষায়...", "Turn-on signal sent, waiting for it to start...");
                    render();
                    pollUntilOn(pc, true, 150000);
                } finally {
                    endJob(pc, j);
                    render();
                }
            }
        });
    }

    // Unlock a PC that is reachable. Runs on the worker thread.
    void unlockBody(Pc pc, Job j) {
        pc.msg = t("আনলক করা হচ্ছে...", "Unlocking...");
        render();
        Result u = httpPost(pc.ip, "/unlock", 30000, j);
        if (j != null && j.cancelled) return;
        applyResult(pc, u);
        pc.msg = u.ok ? t("আনলক সম্পন্ন", "Unlocked") : u.message;
        logAction(pc.name, "unlock", u.ok, pc.msg);
    }

    // Poll /status until the PC answers (or the job is cancelled / times out).
    boolean pollUntilOn(final Pc pc, boolean unlockWhenUp, long timeoutMs) {
        Job j = pc.job;
        try {
            long deadline = System.currentTimeMillis() + timeoutMs;
            while (System.currentTimeMillis() < deadline) {
                if (j == null || j.cancelled) return false;
                Result r = httpPost(pc.ip, "/status", 2500, j);
                if (j == null || j.cancelled) return false;
                if (r.reachable) {
                    applyResult(pc, r);
                    if (unlockWhenUp) unlockBody(pc, j);
                    else pc.msg = t("চালু হয়েছে", "Turned on");
                    return true;
                }
                long left = (deadline - System.currentTimeMillis()) / 1000;
                pc.msg = t("চালু হওয়ার অপেক্ষায়... (আর ", "Waiting for it to start... (") + left + t(" সেকেন্ড)", " seconds)");
                render();
                try { Thread.sleep(5000); } catch (InterruptedException ignored) { return false; }
            }
            if (j != null && !j.cancelled) {
                pc.status = 2;
                pc.msg = t("চালু হয়নি। LAN ক্যাবল, BIOS-এ Wake on LAN ও মেইন পাওয়ার চালু আছে কি না দেখুন।", "It did not turn on. Check the LAN cable, Wake on LAN in the BIOS, and mains power.");
            }
            return false;
        } finally {
            endJob(pc, j);
            render();
        }
    }

    void wakeAndUnlockAll() {
        if (!ready()) return;
        final List<Pc> targets = new ArrayList<Pc>();
        for (Pc p : currentPcs()) if (p.job == null) targets.add(p);
        if (targets.isEmpty()) { toast(t("কাজ চলছে, একটু অপেক্ষা করুন", "Work in progress, please wait")); return; }
        final Map<Pc, Job> startedJobs = new HashMap<Pc, Job>();
        for (Pc pc : targets) {
            startJob(pc, "wake");
            startedJobs.put(pc, pc.job);
            pc.msg = t("অবস্থা যাচাই হচ্ছে...", "Checking status...");
        }
        render();
        pool.execute(new Runnable() {
            public void run() {
                // 1) which PCs are already on? unlock those now
                final List<Pc> off = Collections.synchronizedList(new ArrayList<Pc>());
                final CountDownLatch latch = new CountDownLatch(targets.size());
                for (final Pc pc : targets) {
                    final Job j = pc.job;
                    pool.execute(new Runnable() {
                        public void run() {
                            try {
                                if (j == null || j.cancelled) return;
                                Result r = httpPost(pc.ip, "/status", 3000, j);
                                if (j.cancelled) return;
                                if (r.reachable) {
                                    applyResult(pc, r);
                                    unlockBody(pc, j);
                                    endJob(pc, j);
                                } else {
                                    off.add(pc);
                                }
                            } finally {
                                latch.countDown();
                                render();
                            }
                        }
                    });
                }
                try { latch.await(40, TimeUnit.SECONDS); } catch (Exception ignored) {}

                // 2) wake the rest, then unlock each as it comes up
                final List<Pc> waiting = new ArrayList<Pc>();
                for (Pc pc : new ArrayList<Pc>(off)) {
                    if (pc.job == null || pc.job.cancelled) continue;
                    if (pc.mac.isEmpty()) {
                        endJob(pc, startedJobs.get(pc));
                        pc.status = 2;
                        pc.msg = t("বন্ধ আছে, কিন্তু MAC ঠিকানা নেই বলে অন করা যাচ্ছে না", "Off, but cannot be turned on because there is no MAC address");
                    } else {
                        pc.msg = t("অন করার সিগন্যাল পাঠানো হচ্ছে...", "Sending the turn-on signal...");
                        waiting.add(pc);
                    }
                }
                render();
                for (Pc pc : waiting) sendWol(pc);
                final CountDownLatch latch2 = new CountDownLatch(waiting.size());
                for (final Pc pc : waiting) {
                    pool.execute(new Runnable() {
                        public void run() {
                            try { pollUntilOn(pc, true, 150000); }
                            finally { latch2.countDown(); render(); }
                        }
                    });
                }
                try { latch2.await(180, TimeUnit.SECONDS); } catch (Exception ignored) {}
                for (Pc pc : targets) endJob(pc, startedJobs.get(pc));
                toast(t("সব চালু ও আনলক শেষ হয়েছে", "Turn on & unlock all finished"));
                render();
            }
        });
    }

    String phoneIp() {
        try {
            WifiManager wm = (WifiManager) getApplicationContext()
                    .getSystemService(Context.WIFI_SERVICE);
            int ip = wm.getConnectionInfo().getIpAddress();
            if (ip != 0) {
                return (ip & 0xff) + "." + ((ip >> 8) & 0xff) + "."
                        + ((ip >> 16) & 0xff) + "." + ((ip >> 24) & 0xff);
            }
        } catch (Exception ignored) {}
        try {
            Enumeration<NetworkInterface> ifs = NetworkInterface.getNetworkInterfaces();
            while (ifs.hasMoreElements()) {
                NetworkInterface ni = ifs.nextElement();
                String n = ni.getName() == null ? "" : ni.getName().toLowerCase(Locale.ROOT);
                if (!n.startsWith("wlan") && !n.startsWith("eth")) continue;
                Enumeration<InetAddress> addrs = ni.getInetAddresses();
                while (addrs.hasMoreElements()) {
                    InetAddress a = addrs.nextElement();
                    if (!a.isLoopbackAddress() && a.getHostAddress().indexOf(':') < 0)
                        return a.getHostAddress();
                }
            }
        } catch (Exception ignored) {}
        return null;
    }

    // Identifies the Wi-Fi network the phone is on: subnet + gateway.
    // PCs are tagged with it so only the current Wi-Fi's PCs are shown.
    String networkKey() {
        String ip = phoneIp();
        if (ip == null || !validIp(ip)) return "";
        String base = ip.substring(0, ip.lastIndexOf('.') + 1);
        String gw = "";
        try {
            WifiManager wm = (WifiManager) getApplicationContext()
                    .getSystemService(Context.WIFI_SERVICE);
            DhcpInfo dhcp = wm.getDhcpInfo();
            if (dhcp != null && dhcp.gateway != 0) {
                int g = dhcp.gateway;
                gw = (g & 0xff) + "." + ((g >> 8) & 0xff) + "."
                        + ((g >> 16) & 0xff) + "." + ((g >> 24) & 0xff);
            }
        } catch (Exception ignored) {}
        return base + "|" + gw;
    }

    boolean onCurrentNetwork(Pc p) {
        return onCurrentNetwork(p, networkKey());
    }

    boolean onCurrentNetwork(Pc p, String key) {
        if (key.isEmpty()) return true;          // no Wi-Fi: show everything
        if (p.net == null || p.net.isEmpty()) {
            // PC saved by an older version: belongs to this network if its
            // IP is in the current subnet
            String base = key.substring(0, key.indexOf('|'));
            return p.ip.startsWith(base);
        }
        return key.equals(p.net);
    }

    // Reads the Wi-Fi key once per call (it used to be re-read for every PC).
    List<Pc> currentPcs() {
        String key = networkKey();
        List<Pc> out = new ArrayList<Pc>();
        for (Pc p : pcs) if (onCurrentNetwork(p, key)) out.add(p);
        return out;
    }

    String subnetBroadcast(String ip) {
        if (!validIp(ip)) return null;
        return ip.substring(0, ip.lastIndexOf('.') + 1) + "255";
    }

    String broadcastAddress() {
        try {
            WifiManager wm = (WifiManager) getApplicationContext()
                    .getSystemService(Context.WIFI_SERVICE);
            DhcpInfo dhcp = wm.getDhcpInfo();
            if (dhcp != null && dhcp.ipAddress != 0) {
                int bc = (dhcp.ipAddress & dhcp.netmask) | ~dhcp.netmask;
                return (bc & 0xff) + "." + ((bc >> 8) & 0xff) + "."
                        + ((bc >> 16) & 0xff) + "." + ((bc >> 24) & 0xff);
            }
        } catch (Exception ignored) {}
        String ip = phoneIp();
        return ip == null ? null : subnetBroadcast(ip);
    }

    void discover() { discover(null); }

    void discover(final Runnable onDone) {
        if (discovering) { toast(t("খোঁজা চলছে, একটু অপেক্ষা করুন", "Search in progress, please wait")); return; }
        final String myIp = phoneIp();
        if (myIp == null || !validIp(myIp)) {
            toast(t("Wi-Fi সংযোগ পাওয়া যাচ্ছে না। ল্যাবের Wi-Fi-তে যুক্ত হয়ে আবার চেষ্টা করুন।", "No Wi-Fi connection found. Join the lab Wi-Fi and try again."));
            if (discoverSpinner != null) discoverSpinner.setVisibility(View.GONE);
            if (discoverBtn != null) discoverBtn.setEnabled(true);
            return;
        }
        discovering = true;
        ui.post(new Runnable() {
            public void run() {
                if (discoverSpinner != null) discoverSpinner.setVisibility(View.VISIBLE);
                if (discoverBtn != null) {
                    discoverBtn.setEnabled(false);
                    discoverBtn.setText(t("খোঁজা হচ্ছে...", "Searching..."));
                    discoverBtn.setCompoundDrawables(null, null, null, null);
                }
            }
        });
        pool.execute(new Runnable() {
            public void run() {
              boolean doneCalled = false;
              try {
                final String base = myIp.substring(0, myIp.lastIndexOf('.') + 1);
                final List<String> found = Collections.synchronizedList(new ArrayList<String>());
                ExecutorService scan = Executors.newFixedThreadPool(64);
                final CountDownLatch latch = new CountDownLatch(254);
                for (int i = 1; i <= 254; i++) {
                    final String ip = base + i;
                    scan.execute(new Runnable() {
                        public void run() {
                            if (!ip.equals(myIp)) {
                                Socket s = null;
                                try {
                                    s = new Socket();
                                    s.connect(new InetSocketAddress(ip, PORT), 350);
                                    found.add(ip);
                                } catch (Exception ignored) {
                                } finally {
                                    try { if (s != null) s.close(); } catch (Exception ignored) {}
                                }
                            }
                            latch.countDown();
                        }
                    });
                }
                try { latch.await(30, TimeUnit.SECONDS); } catch (Exception ignored) {}
                scan.shutdownNow();

                int fresh = 0;
                String key = networkKey();
                String cachedToken = token();
                for (String ip : found) {
                    Pc pc = findByIpOnNetwork(ip, key);
                    boolean isNew = pc == null;
                    if (isNew) { pc = new Pc(ip, ip, ""); pcs.add(pc); fresh++; }
                    pc.net = key;
                    if (!cachedToken.isEmpty()) {
                        Result r = httpPost(ip, "/status", 3000);
                        applyResult(pc, r);
                    } else {
                        pc.status = 1;
                        pc.msg = t("পাওয়া গেছে, Master password দিলে নাম ও MAC সংরক্ষিত হবে", "Found; enter the Master password and the name and MAC will be saved");
                    }
                    // IP changed? Same MAC on this network = same PC: move the
                    // saved card (name/group) to the new IP instead of duplicating.
                    if (!pc.mac.isEmpty()) {
                        for (Pc other : new ArrayList<Pc>(pcs)) {
                            if (other != pc && pc.mac.equalsIgnoreCase(other.mac)
                                    && key.equals(other.net)) {
                                if (other.name != null && !other.name.equals(other.ip)) pc.name = other.name;
                                if (pc.group.isEmpty()) pc.group = other.group;
                                pcs.remove(other);
                                fresh = Math.max(0, fresh - 1);
                            }
                        }
                    }
                }
                save();
                discovering = false;
                toast(found.isEmpty() ? t("কোনো পিসি পাওয়া যায়নি। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন।", "No PCs found. Check the PCs are on and on the same Wi-Fi.")
                        : (fresh > 0 ? fresh + t("টি নতুন পিসি যোগ হয়েছে", " new PCs added")
                                      : t("নতুন কোনো পিসি পাওয়া যায়নি, তালিকা হালনাগাদ হয়েছে", "No new PCs found; the list is up to date")));
                render();
                doneCalled = true;
                if (onDone != null) ui.post(onDone);
              } catch (RuntimeException e) {
                toast(t("খোঁজা ব্যর্থ হয়েছে, আবার চেষ্টা করুন", "Search failed, try again"));
              } finally {
                discovering = false;
                if (!doneCalled && onDone != null) ui.post(onDone);
                ui.post(new Runnable() {
                    public void run() {
                        if (discoverSpinner != null) discoverSpinner.setVisibility(View.GONE);
                        if (discoverBtn != null) {
                            discoverBtn.setEnabled(true);
                            setIconLabel(discoverBtn, t("নেটওয়ার্কে পিসি খুঁজুন", "Find PCs on the network"), R.drawable.ic_search, MUTED, 18);
                        }
                    }
                });
              }
            }
        });
    }

    // ---------- theme (11) ----------
    boolean isNightNow() {
        return (getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK)
                == Configuration.UI_MODE_NIGHT_YES;
    }

    void applyPalette() {
        nightMode = resolveNight();
        if (nightMode) {
            BG = 0xFF121417; SURFACE = 0xFF1C2026; INK = 0xFFE8ECF1; MUTED = 0xFF9AA4B0;
            LINE = 0xFF2C333B; ACCENT = 0xFF4FB3BC; ACCENT_SOFT = 0xFF1E3A3D; NEUTRAL_SOFT = 0xFF262C34;
            OK = 0xFF5CC495; OK_SOFT = 0xFF1D3A2D; BAD = 0xFFE57B78; BAD_SOFT = 0xFF3D2427;
            WARN = 0xFFE0A85A; WARN_SOFT = 0xFF3A3020;
            FIELD_BG = 0xFF262C34; FIELD_BORDER = 0xFF3A424C;
        } else {
            BG = 0xFFF7F8FA; SURFACE = 0xFFFFFFFF; INK = 0xFF1F2733; MUTED = 0xFF75808E;
            LINE = 0xFFE7EAF0; ACCENT = 0xFF0E7C86; ACCENT_SOFT = 0xFFE6F2F3; NEUTRAL_SOFT = 0xFFF1F4F7;
            OK = 0xFF2E8B62; OK_SOFT = 0xFFEAF5EF; BAD = 0xFFC0504D; BAD_SOFT = 0xFFFBEDED;
            WARN = 0xFFB7791F; WARN_SOFT = 0xFFFBF3E2;
            FIELD_BG = 0xFFFBFCFD; FIELD_BORDER = LINE;
        }
    }
    boolean nightMode = false;
    Button headline, allUnlock, allLock, allOff, discoverBtn;
    ProgressBar discoverSpinner;
    LinearLayout pullBar;
    ImageView pullIcon;
    ImageView selectAllBox;
    ObjectAnimator pullSpin;

    void refreshBulkLabels() {
        if (headline == null) return;
        setBulk(headline, bulkRunning("wake"), t("সব চালু ও আনলক", "Turn on & unlock all"), R.drawable.ic_power, ACCENT, ACCENT);
        setBulk(allUnlock, bulkRunning("unlock"), t("সব আনলক", "Unlock all"), R.drawable.ic_unlock, ACCENT, ACCENT);
        setBulk(allLock, bulkRunning("lock"), t("সব লক", "Lock all"), R.drawable.ic_lock, MUTED, INK);
        setBulk(allOff, bulkRunning("shutdown"), t("সব বন্ধ", "Shut down all"), R.drawable.ic_power, BAD, BAD);
    }

    void setBulk(Button b, boolean running, String label, int icon, int iconTint, int textColor) {
        if (running) {
            b.setText(t("থামান", "Stop"));
            b.setTextColor(BAD);
        } else {
            setIconLabel(b, label, icon, iconTint, 18);
            b.setTextColor(textColor);
        }
    }

    // ---- pull-to-refresh bar ----
    void setPullHeight(int px) {
        LinearLayout.LayoutParams lp2 = (LinearLayout.LayoutParams) pullBar.getLayoutParams();
        lp2.height = px;
        pullBar.setLayoutParams(lp2);
    }

    void animatePullHeight(int to) {
        int from = Math.max(0, pullBar.getLayoutParams().height);
        ValueAnimator va = ValueAnimator.ofInt(from, to);
        va.setDuration(180);
        va.addUpdateListener(new ValueAnimator.AnimatorUpdateListener() {
            public void onAnimationUpdate(ValueAnimator a) { setPullHeight((Integer) a.getAnimatedValue()); }
        });
        va.start();
    }

    void startPullRefresh() {
        buzz(20);
        animatePullHeight(ROW);
        if (pullSpin == null) {
            pullSpin = ObjectAnimator.ofFloat(pullIcon, "rotation", 0f, 360f);
            pullSpin.setDuration(700);
            pullSpin.setRepeatCount(ObjectAnimator.INFINITE);
            pullSpin.setInterpolator(new LinearInterpolator());
        }
        pullSpin.start();
        refreshAll();
        if (currentPcs().isEmpty() || token().isEmpty()) {
            ui.postDelayed(new Runnable() { public void run() { hidePullIndicator(); } }, 800);
        }
    }

    void hidePullIndicator() {
        if (pullSpin != null) pullSpin.cancel();
        if (pullIcon != null) pullIcon.setRotation(0);
        if (pullBar != null) animatePullHeight(0);
    }

    // ---- theme: device default, or the user's choice (1) ----
    int themeIconRes() {
        String m = getSharedPreferences("labcontrol", MODE_PRIVATE).getString("theme", "system");
        if (m.equals("light")) return R.drawable.ic_sun;
        if (m.equals("dark")) return R.drawable.ic_moon;
        return R.drawable.ic_monitor;
    }

    boolean resolveNight() {
        String m = getSharedPreferences("labcontrol", MODE_PRIVATE).getString("theme", "system");
        if (m.equals("dark")) return true;
        if (m.equals("light")) return false;
        return isNightNow();
    }

    void themeDialog() {
        final String[] names = {t("ডিফল্ট", "Default"), t("লাইট", "Light"), t("ডার্ক", "Dark")};
        final String[] keys = {"system", "light", "dark"};
        final int[] iconsArr = {R.drawable.ic_monitor, R.drawable.ic_sun, R.drawable.ic_moon};
        final String cur = prefs.getString("theme", "system");

        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(0, dp(4), 0, dp(4));
        final AlertDialog[] holder = new AlertDialog[1];

        for (int i = 0; i < names.length; i++) {
            final String key = keys[i];
            boolean selected = cur.equals(key);
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(dp(18), dp(12), dp(18), dp(12));
            row.setBackground(ripple(new ColorDrawable(Color.TRANSPARENT)));
            ImageView iv = new ImageView(this);
            iv.setImageDrawable(icon(iconsArr[i], selected ? ACCENT : MUTED, 22));
            row.addView(iv, lp(dp(22), dp(22), 0));
            TextView label = text(names[i], 15, selected ? ACCENT : INK, selected);
            LinearLayout.LayoutParams llp = lp(0, -2, 1);
            llp.leftMargin = dp(14);
            row.addView(label, llp);
            if (selected) {
                ImageView check = new ImageView(this);
                check.setImageDrawable(icon(R.drawable.ic_check, ACCENT, 18));
                row.addView(check, lp(dp(18), dp(18), 0));
            }
            row.setOnClickListener(new View.OnClickListener() {
                public void onClick(View v) {
                    dismissSafe(holder[0]);
                    if (key.equals(prefs.getString("theme", "system"))) return;
                    if (busyAny()) {
                        toast(t("কাজ শেষ হলে থিম বদলাবে", "The theme will change when the work finishes"));
                        return;
                    }
                    persistUiState();
                    prefs.edit().putString("theme", key).apply();
                    for (Dialog d : new ArrayList<Dialog>(openDialogs)) dismissSafe(d);
                    openDialogs.clear();
                    preserveSessionOnRecreate = true;
                    recreate();
                }
            });
            panel.addView(row, lp(-1, -2, 0));
        }

        holder[0] = new TrackedBuilder(this)
                .setTitle(t("থিম", "Theme"))
                .setView(panel)
                .setNegativeButton(t("বাতিল", "Cancel"), null).create();
        holder[0].show();
    }

    // ---- language: Bengali (default) or English, whole app follows ----
    void languageDialog() {
        final String[] names = {"বাংলা", "English"};
        final String[] keys = {"bn", "en"};
        final String cur = prefs.getString("language", "bn");

        LinearLayout panel = new LinearLayout(this);
        panel.setOrientation(LinearLayout.VERTICAL);
        panel.setPadding(0, dp(4), 0, dp(4));
        final AlertDialog[] holder = new AlertDialog[1];

        for (int i = 0; i < names.length; i++) {
            final String key = keys[i];
            boolean selected = cur.equals(key);
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(dp(18), dp(12), dp(18), dp(12));
            row.setBackground(ripple(new ColorDrawable(Color.TRANSPARENT)));
            TextView label = text(names[i], 15, selected ? ACCENT : INK, selected);
            row.addView(label, lp(0, -2, 1));
            if (selected) {
                ImageView check = new ImageView(this);
                check.setImageDrawable(icon(R.drawable.ic_check, ACCENT, 18));
                row.addView(check, lp(dp(18), dp(18), 0));
            }
            row.setOnClickListener(new View.OnClickListener() {
                public void onClick(View v) {
                    dismissSafe(holder[0]);
                    if (key.equals(prefs.getString("language", "bn"))) return;
                    if (busyAny()) {
                        toast(t("কাজ শেষ হলে ভাষা বদলাবে",
                                "The language will change when the work finishes"));
                        return;
                    }
                    persistUiState();
                    prefs.edit().putString("language", key).apply();
                    for (Dialog d : new ArrayList<Dialog>(openDialogs)) {
                        try { d.dismiss(); } catch (Exception ignored) {}
                    }
                    openDialogs.clear();
                    preserveSessionOnRecreate = true;
                    recreate();
                }
            });
            panel.addView(row, lp(-1, -2, 0));
        }

        holder[0] = new TrackedBuilder(this)
                .setTitle(t("ভাষা / Language", "ভাষা / Language"))
                .setView(panel)
                .setNegativeButton(t("বাতিল", "Cancel"), null).create();
        holder[0].show();
    }

    boolean busyAny() {
        for (Pc p : pcs) if (p.job != null) return true;
        return false;
    }


    // ---------- filters & groups (5) ----------
    View filterBar() {
        LinearLayout wrap = new LinearLayout(this);
        wrap.setOrientation(LinearLayout.VERTICAL);
        int onCount = 0, offCount = 0;
        for (Pc p : currentPcs()) {
            if (p.status == 1) onCount++;
            else if (p.status == 2) offCount++;
        }
        HorizontalScrollView hs = new HorizontalScrollView(this);
        hs.setHorizontalScrollBarEnabled(false);
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.addView(chip(t("সব · ", "All · ") + currentPcs().size(), filterStatus == 0, new Runnable() {
            public void run() { filterStatus = 0; persistUiState(); render(); } }));
        row.addView(chip(t("অনলাইন · ", "Online · ") + onCount, filterStatus == 1, new Runnable() {
            public void run() { filterStatus = 1; persistUiState(); render(); } }));
        row.addView(chip(t("বন্ধ · ", "Off · ") + offCount, filterStatus == 2, new Runnable() {
            public void run() { filterStatus = 2; persistUiState(); render(); } }));
        hs.addView(row);
        wrap.addView(hs);

        List<String> groups = groups();
        if (!groups.isEmpty()) {
            HorizontalScrollView hs2 = new HorizontalScrollView(this);
            hs2.setHorizontalScrollBarEnabled(false);
            LinearLayout row2 = new LinearLayout(this);
            row2.setOrientation(LinearLayout.HORIZONTAL);
            row2.addView(chip(t("সব গ্রুপ", "All groups"), filterGroup == null, new Runnable() {
                public void run() { filterGroup = null; persistUiState(); render(); } }));
            for (final String g : groups) {
                row2.addView(chip(g, g.equals(filterGroup), new Runnable() {
                    public void run() { filterGroup = g; persistUiState(); render(); } }));
            }
            hs2.addView(row2);
            wrap.addView(hs2, lpTop(-1, -2, 0, 6));
        }
        LinearLayout.LayoutParams wp = lpTop(-1, -2, 0, 0);
        wp.bottomMargin = dp(10);
        wrap.setLayoutParams(wp);
        return wrap;
    }

    TextView chip(String label, boolean isSelected, Runnable onTap) {
        final Runnable tap = onTap;
        TextView t = text(label, 13, isSelected ? ACCENT : INK, isSelected);
        t.setGravity(Gravity.CENTER);
        t.setMinHeight(SMALL);
        t.setMinimumHeight(SMALL);
        t.setPadding(dp(16), 0, dp(16), 0);
        GradientDrawable chipBg = isSelected ? rounded(ACCENT_SOFT, 24) : bordered(SURFACE, 24);
        if (isSelected) chipBg.setStroke(dp(1), ACCENT);
        t.setBackground(ripple(chipBg));
        LinearLayout.LayoutParams p = lp(-2, SMALL, 0);
        p.rightMargin = dp(8);
        t.setLayoutParams(p);
        t.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { tap.run(); }
        });
        return t;
    }

    List<String> groups() {
        TreeSet<String> set = new TreeSet<String>();
        for (Pc p : pcs) if (onCurrentNetwork(p) && p.group != null && !p.group.isEmpty()) set.add(p.group);
        return new ArrayList<String>(set);
    }

    // (6) name order A-Z, as the user asked
    List<Pc> visiblePcs() {
        List<Pc> out = new ArrayList<Pc>();
        for (Pc p : pcs) {
            if (!onCurrentNetwork(p)) continue;
            if (filterStatus == 1 && p.status != 1) continue;
            if (filterStatus == 2 && p.status != 2) continue;
            if (filterGroup != null && !filterGroup.equals(p.group)) continue;
            out.add(p);
        }
        Collections.sort(out, new Comparator<Pc>() {
            public int compare(Pc a, Pc b) {
                return a.name.compareToIgnoreCase(b.name);
            }
        });
        return out;
    }

    View wifiBanner() {                                                     // (10)
        TextView t = text(t("Wi-Fi সংযোগ নেই। ল্যাবের Wi-Fi-তে যুক্ত হলে পিসি খোঁজা ও অন করা যাবে।", "No Wi-Fi connection. Join the lab Wi-Fi to find and turn on PCs."), 13, WARN, false);
        t.setPadding(dp(14), dp(10), dp(14), dp(10));
        t.setBackground(rounded(WARN_SOFT, 12));
        LinearLayout.LayoutParams p = lpTop(-1, -2, 0, 0);
        p.bottomMargin = dp(10);
        t.setLayoutParams(p);
        return t;
    }

    String ago(long t) {                                                    // (7)
        long s = (System.currentTimeMillis() - t) / 1000;
        if (s < 60) return t("এইমাত্র", "Just now");
        if (s < 3600) return (s / 60) + t(" মিনিট আগে", " minutes ago");
        if (s < 86400) return (s / 3600) + t(" ঘণ্টা আগে", " hours ago");
        return (s / 86400) + t(" দিন আগে", " days ago");
    }

    void buzz(long ms) {
        try {
            android.os.Vibrator v = (android.os.Vibrator) getSystemService(VIBRATOR_SERVICE);
            if (v != null && v.hasVibrator()) v.vibrate(ms);
        } catch (Exception ignored) {
            // no vibrator hardware, or permission revoked by the user: skip silently
        }
    }

    void copyToClipboard(String label, String value) {
        ClipboardManager cm = (ClipboardManager) getSystemService(CLIPBOARD_SERVICE);
        if (cm != null) cm.setPrimaryClip(ClipData.newPlainText(label, value));
        toast(label + t(" কপি হয়েছে", " copied"));
    }

    String joinDots(List<String> parts) {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < parts.size(); i++) {
            if (i > 0) sb.append("  •  ");
            sb.append(parts.get(i));
        }
        return sb.toString();
    }

    // (9) action history, kept to the last 100 entries
    void logAction(String pcName, String action, boolean ok, String msg) {
        synchronized (ScheduleReceiver.LOG_LOCK) {
        try {
            JSONArray arr = new JSONArray(prefs.getString("log", "[]"));
            JSONObject o = new JSONObject();
            o.put("t", System.currentTimeMillis());
            o.put("pc", pcName);
            o.put("a", label(action));
            o.put("ok", ok);
            o.put("m", msg == null ? "" : msg);
            JSONArray out = new JSONArray();
            for (int i = Math.max(0, arr.length() - 99); i < arr.length(); i++) out.put(arr.get(i));
            out.put(o);
            prefs.edit().putString("log", out.toString()).apply();
        } catch (Exception ignored) {}
        }
    }

    void showHistory() {
        LinearLayout box = dialogBox();
        android.widget.ScrollView scroll = new android.widget.ScrollView(this);
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(list);
        box.addView(scroll, lp(-1, dialogScrollHeight(430), 0));
        int shown = 0;
        try {
            JSONArray arr = new JSONArray(prefs.getString("log", "[]"));
            SimpleDateFormat fmt = new SimpleDateFormat("dd/MM  HH:mm", Locale.US);
            for (int i = arr.length() - 1; i >= 0 && shown < 60; i--, shown++) {
                JSONObject o = arr.getJSONObject(i);
                boolean ok = o.optBoolean("ok");
                // Two rows so nothing is cut off: full PC name on the
                // first row, action + date/time + badge on the second.
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.VERTICAL);
                row.setPadding(dp(10), dp(8), dp(10), dp(8));
                row.setBackground(rounded(NEUTRAL_SOFT, 12));
                LinearLayout.LayoutParams rp = lpTop(-1, -2, 0, shown == 0 ? 0 : 5);
                row.setLayoutParams(rp);

                TextView name = text(o.optString("pc"), 13, INK, true);
                row.addView(name, lp(-1, -2, 0));

                LinearLayout second = new LinearLayout(this);
                second.setOrientation(LinearLayout.HORIZONTAL);
                second.setGravity(Gravity.CENTER_VERTICAL);
                TextView when = text(historyActionText(o.optString("a")) + "  •  "
                        + fmt.format(new Date(o.optLong("t"))), 12, MUTED, false);
                second.addView(when, lp(0, -2, 1));

                TextView pill = text(ok ? t("সফল", "Success") : t("ব্যর্থ", "Failed"), 11, ok ? OK : BAD, true);
                pill.setSingleLine(true);
                pill.setPadding(dp(6), dp(2), dp(6), dp(2));
                pill.setBackground(rounded(ok ? OK_SOFT : BAD_SOFT, 10));
                LinearLayout.LayoutParams pp = lp(-2, -2, 0);
                pp.leftMargin = dp(6);
                second.addView(pill, pp);
                row.addView(second, lpTop(-1, -2, 0, 3));
                list.addView(row);
            }
        } catch (Exception ignored) {}
        if (shown == 0) {
            TextView none = text(t("এখনো কোনো কাজ সম্পন্ন হয়নি।", "No actions completed yet."), 13, MUTED, false);
            none.setGravity(Gravity.CENTER);
            list.addView(none, lpTop(-1, -2, 0, 24));
        }
        new TrackedBuilder(this)
                .setTitle(t("কার্যের ইতিহাস", "Action history"))
                .setView(box)
                .setPositiveButton(t("ঠিক আছে", "OK"), null)
                .setNeutralButton(t("ইতিহাস মুছুন", "Clear history"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) {
                        prefs.edit().remove("log").apply();
                        toast(t("ইতিহাস মুছে ফেলা হয়েছে", "History cleared"));
                    }
                }).show();
    }

    // result list in the same card design as the history view
    void showResultDialog(String actionLabel, List<String[]> results) {
        LinearLayout box = dialogBox();
        android.widget.ScrollView scroll = new android.widget.ScrollView(this);
        LinearLayout list = new LinearLayout(this);
        list.setOrientation(LinearLayout.VERTICAL);
        scroll.addView(list);
        box.addView(scroll, lp(-1, Math.min(dialogScrollHeight(430), dp(64) * Math.max(1, results.size())), 0));
        for (int i = 0; i < results.size(); i++) {
            String[] r = results.get(i);
            boolean ok = r[1].equals(t("সফল", "Success"));
            boolean cancelled = r[1].equals(t("বাতিল", "Cancel"));
            // Same two-row card as history: full PC name first, then
            // detail + badge, so the name is never cut off.
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.VERTICAL);
            row.setPadding(dp(10), dp(8), dp(10), dp(8));
            row.setBackground(rounded(NEUTRAL_SOFT, 12));
            row.setLayoutParams(lpTop(-1, -2, 0, i == 0 ? 0 : 5));

            TextView name = text(r[0], 13, INK, true);
            row.addView(name, lp(-1, -2, 0));

            LinearLayout second = new LinearLayout(this);
            second.setOrientation(LinearLayout.HORIZONTAL);
            second.setGravity(Gravity.CENTER_VERTICAL);
            String detail = (r[2] == null) ? "" : r[2];
            second.addView(text(detail, 12, MUTED, false), lp(0, -2, 1));
            TextView pill = text(r[1], 11, ok ? OK : (cancelled ? MUTED : BAD), true);
            pill.setSingleLine(true);
            pill.setPadding(dp(6), dp(2), dp(6), dp(2));
            pill.setBackground(ripple(rounded(ok ? OK_SOFT : (cancelled ? SURFACE : BAD_SOFT), 10)));
            LinearLayout.LayoutParams pp = lp(-2, -2, 0);
            pp.leftMargin = dp(6);
            second.addView(pill, pp);
            row.addView(second, lpTop(-1, -2, 0, 3));
            list.addView(row);
        }
        new TrackedBuilder(this)
                .setTitle(actionLabel + t(" — ফলাফল", " — Results"))
                .setView(box)
                .setPositiveButton(t("ঠিক আছে", "OK"), null).show();
    }

    // (14) confirmation with a Yes button and a clear message
    void askConfirm(String title, String message, final Runnable go) {
        new TrackedBuilder(this)
                .setTitle(title)
                .setMessage(message)
                .setPositiveButton(t("হ্যাঁ", "Yes"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) { go.run(); }
                })
                .setNegativeButton(t("না", "No"), null)
                .show();
    }

    String bulkMessage(String action, int n) {
        if (action.equals("unlock")) return n + t(" টি পিসিতে আনলক পাঠানো হবে। পিসিগুলো চালু থাকতে হবে।", " PCs will receive the unlock command. The PCs must be on.");
        if (action.equals("lock")) return n + t(" টি পিসি লক করা হবে।", " PCs will be locked.");
        if (action.equals("sleep")) return n + t(" টি পিসি স্লিপ মোডে পাঠানো হবে।", " PCs will be put to sleep.");
        if (action.equals("restart")) return n + t(" টি পিসি রিস্টার্ট হবে। খোলা কাজ সেভ করা আছে কি না নিশ্চিত হোন।", " PCs will restart. Make sure open work is saved.");
        if (action.equals("shutdown")) return n + t(" টি পিসি এখনই বন্ধ হবে। খোলা কাজ সেভ করা আছে কি না নিশ্চিত হোন।", " PCs will shut down now. Make sure open work is saved.");
        return n + t(" টি পিসিতে কাজ করা হবে।", " PCs will be acted on.");
    }

    void wakeAllConfirm() {
        if (!ready()) return;
        askConfirm(t("নিশ্চিত করুন", "Confirm"),
                currentPcs().size() + t(" টি পিসি অন করে আনলক করা হবে। বন্ধগুলো চালু হতে কয়েক মিনিট লাগতে পারে।", " PCs will be turned on and unlocked. PCs that are off may take a few minutes to start."),
                new Runnable() { public void run() { wakeAndUnlockAll(); } });
    }

    void groupAction(final String action) {
        if (!ready()) return;
        final List<Pc> targets = currentPcs();
        askConfirm(t("নিশ্চিত করুন", "Confirm"), bulkMessage(action, targets.size()), new Runnable() {
            public void run() { runOn(targets, action); }
        });
    }

    // (8) runs one action on many PCs in parallel; shows a per-PC result list
    void runOn(final List<Pc> targets, final String action) {
        final List<Pc> list = new ArrayList<Pc>();
        for (Pc p : targets) if (p.job == null) list.add(p);
        if (list.isEmpty()) return;
        final Map<Pc, Job> jobs = new HashMap<Pc, Job>();
        for (Pc p : list) {
            jobs.put(p, startJob(p, action));
            p.msg = label(action) + t(" পাঠানো হচ্ছে...", " is being sent...");
        }
        render();
        pool.execute(new Runnable() {
            public void run() {
                final List<String[]> lines = Collections.synchronizedList(new ArrayList<String[]>());
                final AtomicInteger okCount = new AtomicInteger(0);
                final CountDownLatch latch = new CountDownLatch(list.size());
                for (final Pc pc : list) {
                    final Job j = jobs.get(pc);
                    pool.execute(new Runnable() {
                        public void run() {
                            try {
                                Result r = httpPost(pc.ip, "/" + action, action.equals("unlock") ? 30000 : 15000, j);
                                if (j.cancelled) { lines.add(new String[]{pc.name, t("বাতিল", "Cancel"), ""}); return; }
                                applyResult(pc, r);
                                if (r.ok && (action.equals("shutdown") || action.equals("sleep"))) {
                                    pc.status = 2;
                                    pc.msg = action.equals("shutdown") ? t("বন্ধ করা হয়েছে", "Shut down") : t("স্লিপে পাঠানো হয়েছে", "Put to sleep");
                                }
                                if (r.ok) okCount.incrementAndGet();
                                logAction(pc.name, action, r.ok, pc.msg);
                                lines.add(new String[]{pc.name, r.ok ? t("সফল", "Success") : t("ব্যর্থ", "Failed"), pc.msg});
                            } finally {
                                endJob(pc, j);
                                latch.countDown();
                                render();
                            }
                        }
                    });
                }
                try { latch.await(action.equals("unlock") ? 65 : 35, TimeUnit.SECONDS); } catch (Exception ignored) {}
                final List<String[]> copy = new ArrayList<String[]>(lines);
                Collections.sort(copy, new java.util.Comparator<String[]>() {
                    public int compare(String[] a, String[] b) { return a[0].compareTo(b[0]); }
                });
                ui.post(new Runnable() {
                    public void run() {
                        toast(label(action) + ": " + okCount.get() + "/" + list.size() + t(" টি সফল", " succeeded"));
                        showResultDialog(label(action), copy);
                        render();
                    }
                });
            }
        });
    }

    // ---------- multi-select (4) ----------
    void refreshSelectAllBox() {
        if (selectAllBox == null) return;
        if (currentPcs().isEmpty()) { selectAllBox.setVisibility(View.GONE); return; }
        selectAllBox.setVisibility(View.VISIBLE);
        boolean allSelected = selectMode && selected.size() == visiblePcs().size() && !visiblePcs().isEmpty();
        GradientDrawable g = new GradientDrawable();
        g.setCornerRadius(dp(5));
        g.setStroke(dp(2), allSelected ? ACCENT : MUTED);
        g.setColor(allSelected ? ACCENT : SURFACE);
        selectAllBox.setBackground(ripple(g));
        selectAllBox.setImageDrawable(allSelected ? icon(R.drawable.ic_check, Color.WHITE, 12) : null);
    }

    // Tapping the header tick box: start selection with everything checked,
    // or clear it if everything is already checked.
    void toggleSelectAll() {
        List<Pc> vis = visiblePcs();
        if (vis.isEmpty()) return;
        if (!selectMode) {
            selectMode = true;
            selected.clear();
            selected.addAll(vis);
        } else if (selected.size() == vis.size()) {
            selectMode = false;
            selected.clear();
        } else {
            selected.clear();
            selected.addAll(vis);
        }
        render();
    }

    void enterSelect(Pc first) {
        selectMode = true;
        selected.clear();
        selected.add(first);
        toast(t("পিসি নির্বাচন করুন, তারপর কাজ বেছে নিন", "Select PCs, then choose an action"));
        render();
    }

    void exitSelect() {
        selectMode = false;
        selected.clear();
        render();
    }

    void toggleSelect(Pc p) {
        if (!selected.remove(p)) selected.add(p);
        render();
    }

    View selectBar() {
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.VERTICAL);
        bar.setPadding(dp(12), dp(10), dp(12), dp(12));
        bar.setBackground(bordered(ACCENT_SOFT, 14));
        LinearLayout.LayoutParams bp = lpTop(-1, -2, 0, 0);
        bp.bottomMargin = dp(10);
        bar.setLayoutParams(bp);
        bar.addView(text(selected.size() + t(" টি পিসি নির্বাচিত", " PCs selected"), 14, ACCENT, true));

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER);
        bar.addView(row, lpTop(-1, -2, 0, 8));
        ImageButton b1 = colorIconButton(R.drawable.ic_unlock, Color.WHITE, ACCENT, t("আনলক", "Unlock"));
        b1.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { selectedAction("unlock"); } });
        ImageButton b2 = colorIconButton(R.drawable.ic_lock, INK, NEUTRAL_SOFT, t("লক", "Lock"));
        b2.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { selectedAction("lock"); } });
        ImageButton b3 = colorIconButton(R.drawable.ic_moon, MUTED, NEUTRAL_SOFT, t("স্লিপ", "Sleep"));
        b3.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { selectedAction("sleep"); } });
        ImageButton b4 = colorIconButton(R.drawable.ic_restart, MUTED, NEUTRAL_SOFT, t("রিস্টার্ট", "Restart"));
        b4.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { selectedAction("restart"); } });
        ImageButton b5 = colorIconButton(R.drawable.ic_power, BAD, BAD_SOFT, t("বন্ধ", "Shut down"));
        b5.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { selectedAction("shutdown"); } });
        ImageButton b6 = colorIconButton(R.drawable.ic_close, MUTED, NEUTRAL_SOFT, t("বাতিল", "Cancel"));
        b6.setOnClickListener(new View.OnClickListener() { public void onClick(View v) { exitSelect(); } });
        LinearLayout.LayoutParams blp = lp(SMALL, SMALL, 0);
        ImageButton[] group = {b1, b2, b3, b4, b5, b6};
        for (int i = 0; i < group.length; i++) {
            if (i > 0) row.addView(gap(6), lp(dp(6), 1, 0));
            row.addView(group[i], i == 0 ? blp : blp2(blp));
        }
        LinearLayout row2 = new LinearLayout(this);
        row2.setOrientation(LinearLayout.HORIZONTAL);
        bar.addView(row2, lpTop(-1, -2, 0, 8));
        Button fileBtn = neutralButton(t("ফাইল পাঠান", "Send file"), R.drawable.ic_file);
        fileBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) {
                if (selected.isEmpty()) {
                    toast(t("কোনো পিসি নির্বাচন করা হয়নি", "No PC selected"));
                    return;
                }
                pickFileForTargets(new ArrayList<Pc>(selected), null);
            }
        });
        Button groupBtn = neutralButton(t("গ্রুপের নাম", "Group name"), R.drawable.ic_edit);
        groupBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { groupSelectedDialog(); }
        });
        Button deleteBtn = baseButton(t("মুছুন", "Delete"), BAD, BAD_SOFT, false);
        deleteBtn.setTypeface(Typeface.DEFAULT_BOLD);
        setIconLabel(deleteBtn, t("মুছুন", "Delete"), R.drawable.ic_trash, BAD, 18);
        deleteBtn.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { deleteSelected(); }
        });
        row2.addView(fileBtn, lp(0, ROW, 1));
        row2.addView(gap(8), lp(dp(8), 1, 0));
        row2.addView(groupBtn, lp(0, ROW, 1));
        row2.addView(gap(8), lp(dp(8), 1, 0));
        row2.addView(deleteBtn, lp(0, ROW, 1));
        // Normal 14sp text; the shorter "Group name" label fits on
        // one line without shrinking.
        fitButtonRow(new Button[]{fileBtn, groupBtn, deleteBtn},
                new String[]{t("ফাইল পাঠান", "Send file"),
                        t("গ্রুপের নাম", "Group name"),
                        t("মুছুন", "Delete")}, 14f);
        return bar;
    }

    void groupSelectedDialog() {
        if (selected.isEmpty()) { toast(t("কোনো পিসি নির্বাচন করা হয়নি", "No PC selected")); return; }
        LinearLayout box = dialogBox();
        final EditText groupF = field(t("গ্রুপের নাম  •  যেমন ল্যাব-১", "Group name  •  e.g. Lab-1"), false);
        String common = null;
        for (Pc p : selected) {
            if (common == null) common = p.group;
            else if (!common.equals(p.group)) { common = ""; break; }
        }
        if (common != null && !common.isEmpty()) groupF.setText(common);
        box.addView(groupF);
        box.addView(text(t("নির্বাচিত ", "Selected ") + selected.size() + t(" টি পিসিতে এই গ্রুপের নাম বসবে। খালি রাখলে গ্রুপ মুছে যাবে।", " PCs will get this group name. Leave it empty to remove the group."),
                12, MUTED, false), lpTop(-1, -2, 0, 8));
        new TrackedBuilder(this)
                .setTitle(t("গ্রুপের নাম দিন", "Set group name"))
                .setView(box)
                .setPositiveButton(t("সংরক্ষণ", "Save"), new DialogInterface.OnClickListener() {
                    public void onClick(DialogInterface di, int w) {
                        String g = groupF.getText().toString().trim();
                        for (Pc p : selected) p.group = g;
                        if (filterGroup != null && !groups().contains(filterGroup)) filterGroup = null;
                        save();
                        toast(g.isEmpty() ? t("গ্রুপ মুছে ফেলা হয়েছে", "Group removed") : t("গ্রুপ বসানো হয়েছে: ", "Group set: ") + g);
                        exitSelect();
                    }
                })
                .setNegativeButton(t("বাতিল", "Cancel"), null).show();
    }

    void deleteSelected() {
        if (selected.isEmpty()) { toast(t("কোনো পিসি নির্বাচন করা হয়নি", "No PC selected")); return; }
        final List<Pc> targets = new ArrayList<Pc>(selected);
        askConfirm(t("মুছে ফেলুন", "Delete"),
                targets.size() + t(" টি পিসি তালিকা থেকে মুছে ফেলা হবে। পিসিগুলোতে কোনো পরিবর্তন হবে না।", " PCs will be removed from the list. Nothing will change on the PCs themselves."),
                new Runnable() {
                    public void run() {
                        pcs.removeAll(targets);
                        if (filterGroup != null && !groups().contains(filterGroup)) filterGroup = null;
                        save();
                        toast(targets.size() + t(" টি পিসি মুছে ফেলা হয়েছে", " PCs removed"));
                        exitSelect();
                    }
                });
    }

    void selectedAction(final String action) {
        if (selected.isEmpty()) { toast(t("কোনো পিসি নির্বাচন করা হয়নি", "No PC selected")); return; }
        final List<Pc> targets = new ArrayList<Pc>(selected);
        askConfirm(t("নিশ্চিত করুন", "Confirm"), bulkMessage(action, targets.size()), new Runnable() {
            public void run() {
                runOn(targets, action);
                exitSelect();
            }
        });
    }

    View compactCard(final Pc pc) {
        final boolean sel = selected.contains(pc);
        LinearLayout c = new LinearLayout(this);
        c.setOrientation(LinearLayout.HORIZONTAL);
        c.setGravity(Gravity.CENTER_VERTICAL);
        c.setPadding(dp(14), dp(12), dp(14), dp(12));
        c.setBackground(ripple(bordered(sel ? ACCENT_SOFT : SURFACE, 16)));
        LinearLayout.LayoutParams cp = lp(-1, -2, 0);
        cp.bottomMargin = dp(10);
        c.setLayoutParams(cp);

        // empty outlined box, with a tick sign when selected
        ImageView box = new ImageView(this);
        GradientDrawable g = new GradientDrawable();
        g.setCornerRadius(dp(5));
        g.setStroke(dp(2), sel ? ACCENT : MUTED);
        g.setColor(sel ? ACCENT : SURFACE);
        box.setBackground(g);
        box.setPadding(dp(2), dp(2), dp(2), dp(2));
        if (sel) box.setImageDrawable(icon(R.drawable.ic_check, Color.WHITE, 13));
        LinearLayout.LayoutParams bxp = lp(dp(22), dp(22), 0);
        bxp.rightMargin = dp(12);
        c.addView(box, bxp);

        LinearLayout info = new LinearLayout(this);
        info.setOrientation(LinearLayout.VERTICAL);
        info.addView(text(pc.name, 15, INK, true));
        List<String> bits = new ArrayList<String>();
        bits.add(pc.ip);
        if (!pc.mac.isEmpty()) bits.add(pc.mac);
        if (!pc.group.isEmpty()) bits.add(pc.group);
        info.addView(text(joinDots(bits), 12, MUTED, false));
        c.addView(info, lp(0, -2, 1));

        c.setOnClickListener(new View.OnClickListener() {
            public void onClick(View v) { toggleSelect(pc); }
        });
        return c;
    }

    // ---------- first-run wizard (13) ----------
    void setupWizard(final int step) {
        if (step == 0) {
            new TrackedBuilder(this)
                    .setTitle(t("স্বাগতম", "Welcome"))
                    .setMessage(t("তিনটি ধাপে সেটআপ হবে:\n\n১. Master password দিন\n২. ল্যাবের পিসিগুলো খোঁজা হবে\n৩. বন্ধ পিসি অন করতে MAC ঠিকানা যাচাই হবে", "Setup takes three steps:\n\n1. Enter the Master password\n2. The lab PCs will be searched for\n3. MAC addresses will be checked for turning on PCs that are off"))
                    .setCancelable(false)
                    .setPositiveButton(t("শুরু করুন", "Start"), new DialogInterface.OnClickListener() {
                        public void onClick(DialogInterface di, int w) { setupWizard(1); }
                    })
                    .setNegativeButton(t("পরে", "Later"), new DialogInterface.OnClickListener() {
                        public void onClick(DialogInterface di, int w) {
                            prefs.edit().putBoolean("setup_done", true).apply();
                        }
                    }).show();
        } else if (step == 1) {
            tokenDialogThen(new Runnable() { public void run() { setupWizard(2); } });
        } else if (step == 2) {
            discover(new Runnable() { public void run() { setupWizard(3); } });
        } else {
            prefs.edit().putBoolean("setup_done", true).apply();
            List<Pc> current = currentPcs();
            int noMac = 0;
            for (Pc p : current) if (p.mac.isEmpty()) noMac++;
            String msg;
            if (current.isEmpty()) {
                msg = t("কোনো পিসি পাওয়া যায়নি। পিসি চালু ও একই Wi-Fi-তে আছে কি না দেখুন, বা ম্যানুয়ালি যোগ করুন।", "No PCs found. Check the PCs are on and on the same Wi-Fi, or add one manually.");
            } else if (noMac > 0) {
                msg = current.size() + t(" টি পিসি যুক্ত হয়েছে।\n", " PCs added.\n") + noMac
                        + t(" টি পিসির MAC নেই। বন্ধ পিসি অন করতে সম্পাদনা থেকে MAC যোগ করুন।", " PCs have no MAC address. Add it from Edit to turn on a PC that is off.");
            } else {
                msg = current.size() + t(" টি পিসি যুক্ত হয়েছে এবং সবগুলোর MAC আছে।", " PCs added, and all of them have a MAC address.");
            }
            new TrackedBuilder(this).setTitle(t("সেটআপ শেষ", "Setup finished")).setMessage(msg)
                    .setPositiveButton(t("ঠিক আছে", "OK"), null).show();
        }
    }

    // ---------- Validation helpers ----------

    boolean validIp(String ip) {
        if (ip == null) return false;
        String[] parts = ip.split("\\.");
        if (parts.length != 4) return false;
        if (ip.equals("0.0.0.0") || ip.equals("255.255.255.255")) return false;
        for (String p : parts) {
            if (p.isEmpty() || p.length() > 3) return false;
            if (p.length() > 1 && p.charAt(0) == '0') return false;
            try {
                int v = Integer.parseInt(p);
                if (v < 0 || v > 255) return false;
            } catch (Exception e) { return false; }
        }
        return true;
    }

    String normalizeMac(String raw) {
        if (raw == null) return null;
        String hex = raw.trim().replace("-", "").replace(":", "")
                .replace(".", "").replace(" ", "").toUpperCase(Locale.ROOT);
        if (hex.isEmpty()) return "";
        if (hex.length() != 12) return null;
        for (int i = 0; i < 12; i++) {
            char ch = hex.charAt(i);
            if (!((ch >= '0' && ch <= '9') || (ch >= 'A' && ch <= 'F'))) return null;
        }
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < 12; i += 2) {
            if (i > 0) sb.append(':');
            sb.append(hex.substring(i, i + 2));
        }
        return sb.toString();
    }
}
