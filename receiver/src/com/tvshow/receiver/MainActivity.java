package com.tvshow.receiver;

import android.app.Activity;
import android.app.AlertDialog;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.drawable.ColorDrawable;
import android.net.wifi.WifiManager;
import android.net.Uri;
import android.os.Bundle;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.text.InputType;
import android.text.TextUtils;
import android.util.Log;
import android.view.Gravity;
import android.view.InputDevice;
import android.view.KeyEvent;
import android.view.MotionEvent;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.widget.Button;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.net.InetSocketAddress;
import java.io.File;
import java.net.Socket;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;

/**
 * TVShow receiver: discovers a Windows sender on the LAN, then shows the
 * hardware-decoded video full screen with synchronized PCM digital audio.
 */
public final class MainActivity extends Activity
        implements DiscoveryClient.Listener, StreamSession.Listener, SurfaceHolder.Callback {
    private static final String TAG = "TVShow.Main";
    private static final String PREFS = "tvshow";
    private static final String PREF_LAST_HOST = "last_host";
    private static final String PREF_LAST_PORT = "last_port";
    private static final String PREF_LAST_HTTP_PORT = "last_http_port";
    private static final int STATE_DISCOVERY = 0;
    private static final int STATE_CONNECTING = 1;
    private static final int STATE_STREAMING = 2;
    private static final long HUD_VISIBLE_MS = 6500L;
    private static final long TOUCH_PILL_VISIBLE_MS = 5000L;

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Map<String, DiscoveryClient.Device> devices = new LinkedHashMap<>();
    private Runnable hideHudRunnable;

    private SurfaceView surfaceView;
    private FrameLayout root;
    private SurfaceHolder surfaceHolder;
    private boolean surfaceReady;

    private View discoveryOverlay;
    private View connectingOverlay;
    private View hudOverlay;
    private LinearLayout deviceList;
    private ScrollView deviceScroll;
    private ProgressBar scanProgress;
    private TextView scanStatus;
    private TextView emptyHint;
    private Button manualButton;
    private Button refreshButton;
    private Button updateButton;
    private Button cancelButton;
    private RadarView radarView;
    private TextView connectingTitle;
    private TextView connectingSubtitle;
    private TextView hudTitle;
    private TextView hudStats;
    private TextView hudHint;
    private TextView hudExitChip;
    private TextView touchModePill;

    private DiscoveryClient discovery;
    private StreamSession session;
    private WifiManager.WifiLock wifiLock;
    private SharedPreferences prefs;

    private int uiState = STATE_DISCOVERY;
    private String currentHost;
    private int currentPort = DiscoveryClient.CONTROL_PORT;
    private int currentHttpPort = UpdateClient.DEFAULT_HTTP_PORT;
    private StreamSession.SessionInfo currentInfo;
    private boolean returningFromBackground;
    private String lastPostedSignature = "";
    private static final long REMOTE_LONG_PRESS_MS = 700L;
    private static final int TOUCH_DRAG_SLOP = 18;
    private boolean touchMouseDown;
    private boolean touchDragging;
    private boolean touchMulti;
    private boolean inputToPc = true;
    private boolean touchPillGesture;
    private boolean menuLongHandled;
    private long lastMenuUpMs;
    private final Runnable touchPillHideRunnable = () -> {
        if (touchModePill != null) touchModePill.setVisibility(View.GONE);
        touchPillGesture = false;
    };
    private float touchStartX;
    private float touchStartY;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        requestWindowFeature(Window.FEATURE_NO_TITLE);
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        setContentView(R.layout.activity_main);
        prefs = getSharedPreferences(PREFS, MODE_PRIVATE);
        hideHudRunnable = () -> {
            if (uiState == STATE_STREAMING) hudOverlay.setVisibility(View.GONE);
            updateTouchPillVisibility();
        };
        bindViews();
        root.addOnLayoutChangeListener((v, left, top, right, bottom, oldLeft, oldTop, oldRight, oldBottom)
                -> updateSurfaceSize());
        applyImmersiveMode();

        discovery = new DiscoveryClient(this, this);
        surfaceHolder = surfaceView.getHolder();
        surfaceHolder.addCallback(this);

        manualButton.setOnClickListener(v -> showManualDialog());
        refreshButton.setOnClickListener(v -> refreshDiscovery());
        updateButton.setOnClickListener(v -> checkForUpdate());
        touchModePill.setOnClickListener(v -> toggleInputTarget());
        cancelButton.setOnClickListener(v -> cancelAndReturnToDiscovery());
        hudOverlay.setOnClickListener(v -> hideHud());
        surfaceView.setOnClickListener(v -> {
            if (uiState == STATE_STREAMING) showHudAndScheduleHide();
        });
        cancelButton.setVisibility(View.VISIBLE);

        // Keep device capability query off the critical connection path only if needed;
        // it completes in a few milliseconds and is reused for every session.
        DeviceCaps caps = DeviceCaps.query(this);
        Log.i(TAG, "TVShow receiver starting on " + caps.deviceName);

        String extraHost = normalizeHostExtra(getIntent() == null ? null : getIntent().getStringExtra("host"));
            String lastHost = normalizeHostExtra(prefs.getString(PREF_LAST_HOST, null));
            String autoHost = extraHost;
            if (autoHost == null && lastHost != null) {
                int lastPort = prefs.getInt(PREF_LAST_PORT, DiscoveryClient.CONTROL_PORT);
                autoHost = lastPort == DiscoveryClient.CONTROL_PORT
                        ? lastHost : lastHost + ":" + lastPort;
            }
        final String autoConnectHost = autoHost;
        if (autoConnectHost != null) {
            main.postDelayed(() -> {
                if (uiState == STATE_DISCOVERY && session == null) {
                    connectToSpec(autoConnectHost);
                }
            }, 320L);
        } else {
            startDiscovery();
            manualButton.postDelayed(manualButton::requestFocus, 300L);
        }
    }

    private void bindViews() {
        root = findViewById(R.id.root);
        surfaceView = findViewById(R.id.surfaceView);
        discoveryOverlay = findViewById(R.id.discoveryOverlay);
        connectingOverlay = findViewById(R.id.connectingOverlay);
        hudOverlay = findViewById(R.id.hudOverlay);
        deviceList = findViewById(R.id.deviceList);
        deviceScroll = findViewById(R.id.deviceScroll);
        scanProgress = findViewById(R.id.scanProgress);
        scanStatus = findViewById(R.id.scanStatus);
        emptyHint = findViewById(R.id.emptyHint);
        manualButton = findViewById(R.id.manualButton);
        refreshButton = findViewById(R.id.refreshButton);
        updateButton = findViewById(R.id.updateButton);
        cancelButton = findViewById(R.id.cancelButton);
        radarView = findViewById(R.id.radarView);
        connectingTitle = findViewById(R.id.connectingTitle);
        connectingSubtitle = findViewById(R.id.connectingSubtitle);
        hudTitle = findViewById(R.id.hudTitle);
        hudStats = findViewById(R.id.hudStats);
        hudHint = findViewById(R.id.hudHint);
        hudExitChip = findViewById(R.id.hudExitChip);
        touchModePill = findViewById(R.id.touchModePill);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        String host = normalizeHostExtra(intent == null ? null : intent.getStringExtra("host"));
        if (host != null) {
            connectToSpec(host);
        }
    }

    private static String normalizeHostExtra(String host) {
        if (host == null) return null;
        String value = host.trim();
        if (value.isEmpty()) return null;
        return value;
    }

    // ---------------------------------------------------------------------
    // Discovery / idle UI
    // ---------------------------------------------------------------------

    private void startDiscovery() {
        lastPostedSignature = "";
        discovery.start();
    }

    private void refreshDiscovery() {
        if (uiState != STATE_DISCOVERY) return;
        devices.clear();
        lastPostedSignature = "";
        deviceList.removeAllViews();
        emptyHint.setVisibility(View.VISIBLE);
        scanStatus.setTextColor(getColor(R.color.accent));
        scanStatus.setText(R.string.scanning);
        startDiscovery();
        manualButton.requestFocus();
    }

    @Override
    public void onDevicesChanged(List<DiscoveryClient.Device> list) {
        if (uiState != STATE_DISCOVERY) return;
        StringBuilder sig = new StringBuilder();
        for (DiscoveryClient.Device d : list) sig.append(d.host).append('|').append(d.name).append('\n');
        String signature = sig.toString();
        if (signature.equals(lastPostedSignature)) return;
        lastPostedSignature = signature;

        devices.clear();
        for (DiscoveryClient.Device d : list) devices.put(d.host, d);
        scanStatus.setTextColor(getColor(R.color.accent));
        if (devices.isEmpty()) {
            scanStatus.setText(R.string.scanning);
            emptyHint.setVisibility(View.VISIBLE);
        } else {
            scanStatus.setText("发现 " + devices.size() + " 台可投屏的电脑，选择一台开始连接");
            emptyHint.setVisibility(View.GONE);
        }
        renderDevices();
    }

    private void renderDevices() {
        deviceList.removeAllViews();
        boolean first = true;
        for (DiscoveryClient.Device d : devices.values()) {
            View row = buildDeviceRow(d);
            deviceList.addView(row);
            if (first) {
                first = false;
                if (uiState == STATE_DISCOVERY) row.requestFocus();
            }
        }
        if (devices.isEmpty() && uiState == STATE_DISCOVERY) {
            manualButton.requestFocus();
        }
    }

    private View buildDeviceRow(DiscoveryClient.Device d) {
        final float density = getResources().getDisplayMetrics().density;
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setBackgroundResource(R.drawable.bg_card_selector);
        row.setFocusable(true);
        row.setClickable(true);
        row.setPadding(dp(18), dp(15), dp(18), dp(15));
        LinearLayout.LayoutParams rowLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        rowLp.bottomMargin = dp(10);
        row.setLayoutParams(rowLp);
        row.setContentDescription("连接 " + d.name + "，地址 " + d.host);

        TextView badge = new TextView(this);
        badge.setText("PC");
        badge.setGravity(Gravity.CENTER);
        badge.setTextColor(getColor(R.color.accent));
        badge.setTextSize(16);
        badge.setTypeface(android.graphics.Typeface.create("sans-serif-medium",
                android.graphics.Typeface.NORMAL));
        badge.setBackgroundResource(R.drawable.bg_device_badge);
        LinearLayout.LayoutParams badgeLp = new LinearLayout.LayoutParams(dp(56), dp(56));
        row.addView(badge, badgeLp);

        LinearLayout texts = new LinearLayout(this);
        texts.setOrientation(LinearLayout.VERTICAL);
        texts.setPadding(dp(16), 0, dp(12), 0);
        LinearLayout.LayoutParams textLp = new LinearLayout.LayoutParams(0,
                ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        row.addView(texts, textLp);

        TextView name = new TextView(this);
        name.setText(d.name);
        name.setTextColor(getColor(R.color.text_primary));
        name.setTextSize(19);
        name.setSingleLine(true);
        name.setEllipsize(TextUtils.TruncateAt.END);
        name.setTypeface(android.graphics.Typeface.create("sans-serif-medium",
                android.graphics.Typeface.NORMAL));
        texts.addView(name);

        TextView meta = new TextView(this);
        String versionText = d.version == null || d.version.isEmpty() ? "" : "  ·  TVShow " + d.version;
        meta.setText(d.host + ":" + d.port + versionText);
        meta.setTextColor(getColor(R.color.text_muted));
        meta.setTextSize(13);
        meta.setSingleLine(true);
        LinearLayout.LayoutParams metaLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        metaLp.topMargin = dp(4);
        texts.addView(meta, metaLp);

        TextView arrow = new TextView(this);
        arrow.setText("›");
        arrow.setTextColor(getColor(R.color.accent));
        arrow.setTextSize(30);
        arrow.setGravity(Gravity.CENTER);
        row.addView(arrow, new LinearLayout.LayoutParams(dp(32), dp(48)));

        row.setOnClickListener(v -> connectTo(d.host, d.port));
        return row;
    }

    private void showManualDialog() {
        if (uiState != STATE_DISCOVERY) return;
        final EditText input = new EditText(this);
        input.setSingleLine(true);
        input.setHint(R.string.manual_dialog_hint);
        input.setHintTextColor(0xFF6E829E);
        input.setTextColor(getColor(R.color.text_primary));
        input.setTextSize(17);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        input.setImeOptions(EditorInfo.IME_ACTION_DONE);
        input.setBackgroundResource(R.drawable.bg_input);
        input.setPadding(dp(16), dp(14), dp(16), dp(14));
        String lastHost = prefs.getString(PREF_LAST_HOST, "");
        if (!TextUtils.isEmpty(lastHost)) {
            int lastPort = prefs.getInt(PREF_LAST_PORT, DiscoveryClient.CONTROL_PORT);
            input.setText(lastPort == DiscoveryClient.CONTROL_PORT
                    ? lastHost : lastHost + ":" + lastPort);
            input.setSelection(input.getText().length());
        }

        LinearLayout container = new LinearLayout(this);
        container.setPadding(dp(24), dp(8), dp(24), 0);
        container.addView(input, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        final AlertDialog dialog = new AlertDialog.Builder(this)
                .setTitle(R.string.manual_dialog_title)
                .setView(container)
                .setPositiveButton(R.string.connect, null)
                .setNegativeButton(R.string.cancel, null)
                .create();
        dialog.setOnShowListener(d -> {
            Window window = dialog.getWindow();
            if (window != null) {
                window.setSoftInputMode(WindowManager.LayoutParams.SOFT_INPUT_STATE_VISIBLE);
            }
            Button positive = dialog.getButton(AlertDialog.BUTTON_POSITIVE);
            Button negative = dialog.getButton(AlertDialog.BUTTON_NEGATIVE);
            positive.setTextColor(getColor(R.color.accent));
            negative.setTextColor(getColor(R.color.text_muted));
            positive.setOnClickListener(v -> {
                String spec = input.getText().toString().trim();
                if (!isValidHostSpec(spec)) {
                    input.setError("请输入有效的电脑 IP，例如 192.168.1.100");
                    return;
                }
                dialog.dismiss();
                connectToSpec(spec);
            });
            input.setOnEditorActionListener((v, actionId, event) -> {
                if (actionId == EditorInfo.IME_ACTION_DONE) {
                    positive.performClick();
                    return true;
                }
                return false;
            });
            input.requestFocus();
        });
        dialog.show();
    }

    private static boolean isValidHostSpec(String spec) {
        if (spec == null) return false;
        return spec.matches("^[A-Za-z0-9][A-Za-z0-9._-]{0,63}(:\\d{1,5})?$");
    }

    private void connectToSpec(String spec) {
        String normalized = spec.trim();
        if (normalized.startsWith("http://")) normalized = normalized.substring(7);
        if (normalized.startsWith("https://")) normalized = normalized.substring(8);
        while (normalized.endsWith("/")) normalized = normalized.substring(0, normalized.length() - 1);
        if (!isValidHostSpec(normalized)) {
            if (uiState == STATE_DISCOVERY) {
                scanStatus.setText("地址格式无效，请输入如 192.168.1.100 的电脑 IP");
                scanStatus.setTextColor(getColor(R.color.danger));
            }
            return;
        }
        String host = normalized;
        int port = DiscoveryClient.CONTROL_PORT;
        int colon = normalized.lastIndexOf(':');
        if (colon > 0) {
            try {
                host = normalized.substring(0, colon);
                port = Integer.parseInt(normalized.substring(colon + 1));
                if (port < 1 || port > 65535) throw new NumberFormatException("port");
            } catch (Exception e) {
                port = DiscoveryClient.CONTROL_PORT;
                host = normalized;
            }
        }
        connectTo(host, port);
    }

    // ---------------------------------------------------------------------
    // Session lifecycle
    // ---------------------------------------------------------------------

    private void connectTo(String host, int port) {
        if (uiState == STATE_CONNECTING) return;
        if (session != null) {
            session.close();
            session = null;
        }
        if (discovery != null) discovery.stop();
        main.removeCallbacks(hideHudRunnable);
        currentHost = host;
        currentPort = port;
        currentInfo = null;
        lastPostedSignature = "";
        devices.clear();
        deviceList.removeAllViews();

        uiState = STATE_CONNECTING;
        connectingTitle.setText("正在连接 " + host);
        connectingSubtitle.setText(R.string.connecting_sub);
        showOverlayOnly(STATE_CONNECTING);
        acquireWifiLock();
        Log.i(TAG, "Connecting to " + host + ":" + port);

        StreamSession created = new StreamSession(this, host, port,
                surfaceReady ? surfaceHolder.getSurface() : null, this);
        session = created;
        created.start();
    }

    private void cancelAndReturnToDiscovery() {
        if (uiState != STATE_CONNECTING) return;
        cleanupSession();
        uiState = STATE_DISCOVERY;
        showOverlayOnly(STATE_DISCOVERY);
        scanStatus.setTextColor(getColor(R.color.accent));
        scanStatus.setText(R.string.scanning);
        emptyHint.setVisibility(View.VISIBLE);
        startDiscovery();
    }

    @Override
    public void onConfigured(StreamSession source, StreamSession.SessionInfo info) {
        main.post(() -> {
            if (source != session) return;
            currentInfo = info;
            uiState = STATE_STREAMING;
            showOverlayOnly(STATE_STREAMING);
            surfaceView.post(this::updateSurfaceSize);
            currentHttpPort = info.httpPort > 0 ? info.httpPort : UpdateClient.DEFAULT_HTTP_PORT;
            prefs.edit().putString(PREF_LAST_HOST, currentHost)
                    .putInt(PREF_LAST_PORT, currentPort)
                    .putInt(PREF_LAST_HTTP_PORT, currentHttpPort)
                    .apply();
            String scaledNote = info.scaled ? "  ·  本机缩放" : "";
            hudTitle.setText(info.pcName + "  ·  " + info.width + "×" + info.height + "@"
                    + info.fps + "  ·  " + info.codecLabel() + scaledNote);
            hudStats.setText("正在接收画面与数字音频…");
            if (info.allowInput) {
                hudHint.setText(isTouchDevice() ? R.string.hud_hint_control_touch
                        : R.string.hud_hint_control);
                hudExitChip.setText(R.string.hud_exit_chip_control);
            } else {
                hudHint.setText(R.string.hud_hint);
                hudExitChip.setText(R.string.hud_exit_chip);
            }
            inputToPc = true;
            touchPillGesture = false;
            menuLongHandled = false;
            lastMenuUpMs = 0L;
            touchModePill.setText(R.string.touch_mode_pc);
            showHudAndScheduleHide();
            Log.i(TAG, "Streaming UI active: " + info.width + "x" + info.height + "@"
                    + info.fps + " " + info.codec);
        });
    }

    @Override
    public void onStats(StreamSession source, StreamSession.Stats stats) {
        main.post(() -> {
            if (source != session || uiState != STATE_STREAMING) return;
            hudStats.setText(StreamSession.formatStats(stats));
            if (currentInfo != null) {
                hudTitle.setText(currentInfo.pcName + "  ·  " + stats.width + "×" + stats.height
                        + "@" + currentInfo.fps + "  ·  " + stats.codec
                        + (currentInfo.scaled ? "  ·  本机缩放" : ""));
            }
        });
    }

    @Override
    public void onFinished(StreamSession source, String message, boolean isError) {
        main.post(() -> {
            if (source != session || uiState == STATE_DISCOVERY) return;
            final boolean wasStreaming = uiState == STATE_STREAMING;
            cleanupSession();
            currentInfo = null;
            uiState = STATE_DISCOVERY;
            showOverlayOnly(STATE_DISCOVERY);
            String prefix = wasStreaming ? (isError ? "连接中断：" : "投屏结束：")
                    : (isError ? "连接失败：" : "");
            String text = prefix + (message == null || message.isEmpty() ? "请重试" : message);
            scanStatus.setText(text);
            scanStatus.setTextColor(getColor(isError || wasStreaming ? R.color.danger : R.color.accent));
            devices.clear();
            lastPostedSignature = "";
            deviceList.removeAllViews();
            emptyHint.setVisibility(View.VISIBLE);
            startDiscovery();
            manualButton.postDelayed(manualButton::requestFocus, 250);
        });
    }

    private void cleanupSession() {
        main.removeCallbacks(hideHudRunnable);
        hideTouchPill();
        touchPillGesture = false;
        touchMulti = false;
        touchDragging = false;
        touchMouseDown = false;
        StreamSession s = session;
        session = null;
        if (s != null) s.close();
        releaseWifiLock();
    }

    @Override
    protected void onStop() {
        if (uiState != STATE_DISCOVERY || session != null) {
            cleanupSession();
            uiState = STATE_DISCOVERY;
            currentInfo = null;
            showOverlayOnly(STATE_DISCOVERY);
            scanStatus.setTextColor(getColor(R.color.accent));
            scanStatus.setText(R.string.scanning);
            returningFromBackground = true;
        }
        if (discovery != null) discovery.stop();
        super.onStop();
    }

    @Override
    protected void onStart() {
        super.onStart();
        if (returningFromBackground) {
            returningFromBackground = false;
            startDiscovery();
        }
    }

    @Override
    protected void onDestroy() {
        main.removeCallbacksAndMessages(null);
        cleanupSession();
        if (discovery != null) discovery.stop();
        super.onDestroy();
    }

    // ---------------------------------------------------------------------
    // Overlays, HUD, immersive and hardware surface
    // ---------------------------------------------------------------------

    private void showOverlayOnly(int state) {
        main.removeCallbacks(hideHudRunnable);
        discoveryOverlay.setVisibility(state == STATE_DISCOVERY ? View.VISIBLE : View.GONE);
        connectingOverlay.setVisibility(state == STATE_CONNECTING ? View.VISIBLE : View.GONE);
           hudOverlay.setVisibility(View.GONE);
           updateTouchPillVisibility();
           if (state != STATE_STREAMING) resetSurfaceSize();
        applyImmersiveMode();
    }

    /** Letterbox arbitrary video aspect ratios on 16:10 tablets and 16:9 TVs. */
    private void updateSurfaceSize() {
        if (uiState != STATE_STREAMING || currentInfo == null) return;
        int containerW = root.getWidth();
        int containerH = root.getHeight();
        if (containerW <= 0 || containerH <= 0) return;
        float videoAspect = (float) currentInfo.width / (float) currentInfo.height;
        float containerAspect = (float) containerW / (float) containerH;
        int targetW;
        int targetH;
        if (videoAspect > containerAspect) {
            targetW = containerW;
            targetH = Math.round(containerW / videoAspect);
        } else {
            targetH = containerH;
            targetW = Math.round(containerH * videoAspect);
        }
        ViewGroup.LayoutParams params = surfaceView.getLayoutParams();
        if (params instanceof FrameLayout.LayoutParams) {
            FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) params;
            if (lp.width != targetW || lp.height != targetH || lp.gravity != Gravity.CENTER) {
                lp.width = targetW;
                lp.height = targetH;
                lp.gravity = Gravity.CENTER;
                surfaceView.setLayoutParams(lp);
            }
        }
    }

    private void resetSurfaceSize() {
        ViewGroup.LayoutParams params = surfaceView.getLayoutParams();
        if (params instanceof FrameLayout.LayoutParams) {
            FrameLayout.LayoutParams lp = (FrameLayout.LayoutParams) params;
            if (lp.width != ViewGroup.LayoutParams.MATCH_PARENT
                    || lp.height != ViewGroup.LayoutParams.MATCH_PARENT
                    || lp.gravity != Gravity.NO_GRAVITY) {
                lp.width = ViewGroup.LayoutParams.MATCH_PARENT;
                lp.height = ViewGroup.LayoutParams.MATCH_PARENT;
                lp.gravity = Gravity.NO_GRAVITY;
                surfaceView.setLayoutParams(lp);
            }
        }
    }

    private void showHudAndScheduleHide() {
        if (uiState != STATE_STREAMING) return;
        hudOverlay.setVisibility(View.VISIBLE);
        updateTouchPillVisibility();
        main.removeCallbacks(hideHudRunnable);
        main.postDelayed(hideHudRunnable, HUD_VISIBLE_MS);
    }

    private void hideHud() {
        main.removeCallbacks(hideHudRunnable);
        if (uiState == STATE_STREAMING) hudOverlay.setVisibility(View.GONE);
        updateTouchPillVisibility();
    }

    private boolean isTouchDevice() {
        return getPackageManager().hasSystemFeature(PackageManager.FEATURE_TOUCHSCREEN);
    }

    private void updateTouchPillVisibility() {
        if (touchModePill == null) return;
        boolean eligible = uiState == STATE_STREAMING && currentInfo != null
                && currentInfo.allowInput && isTouchDevice()
                && hudOverlay.getVisibility() != View.VISIBLE;
        if (!eligible) {
            hideTouchPill();
            return;
        }
        // The floating button is only a temporary affordance; never leave it
        // over the video. Show it for 5 seconds after HUD hides / a mode switch.
        touchModePill.setVisibility(View.VISIBLE);
        main.removeCallbacks(touchPillHideRunnable);
        main.postDelayed(touchPillHideRunnable, TOUCH_PILL_VISIBLE_MS);
    }

    private void hideTouchPill() {
        main.removeCallbacks(touchPillHideRunnable);
        if (touchModePill != null) touchModePill.setVisibility(View.GONE);
        touchPillGesture = false;
    }

    private void toggleInputTarget() {
        if (uiState != STATE_STREAMING || currentInfo == null || !currentInfo.allowInput) return;
        if (touchMouseDown) {
            sendRemoteButton("left", false);
            touchMouseDown = false;
        }
        touchDragging = false;
        touchMulti = false;
        inputToPc = !inputToPc;
        touchModePill.setText(inputToPc ? R.string.touch_mode_pc : R.string.touch_mode_android);
        Toast.makeText(this, inputToPc
                ? "输入目标已切换到电脑（触摸/遥控/键鼠；长按菜单也可切换）"
                : "输入目标已切换到安卓（触摸/遥控/键鼠操作本机；长按菜单切回）",
                Toast.LENGTH_SHORT).show();
        Log.i(TAG, "Input target -> " + (inputToPc ? "PC" : "Android"));
        updateTouchPillVisibility();
    }

    private static boolean isPointInside(View view, MotionEvent event) {
        if (view == null || view.getVisibility() != View.VISIBLE) return false;
        int[] location = new int[2];
        view.getLocationOnScreen(location);
        float x = event.getRawX();
        float y = event.getRawY();
        return x >= location[0] && x < location[0] + view.getWidth()
                && y >= location[1] && y < location[1] + view.getHeight();
    }

    @Override
    public boolean dispatchKeyEvent(KeyEvent event) {
        if (uiState == STATE_STREAMING) {
            int action = event.getAction();
            int key = event.getKeyCode();
            if (inputControlActive()) {
                if (key == KeyEvent.KEYCODE_MENU || key == KeyEvent.KEYCODE_INFO) {
                    // MENU/INFO are reserved by TVShow in both input targets so
                    // the user can always switch back from Android to PC control.
                    // Long-press or double-press toggles the input target; a
                    // single short press only shows/hides the HUD.
                    if (action == KeyEvent.ACTION_DOWN) {
                        if (event.getRepeatCount() == 0) menuLongHandled = false;
                        else if (!menuLongHandled) {
                            menuLongHandled = true;
                            toggleInputTarget();
                        }
                        return true;
                    }
                    if (action == KeyEvent.ACTION_UP) {
                        if (menuLongHandled) {
                            menuLongHandled = false;
                            return true;
                        }
                        long held = event.getEventTime() - event.getDownTime();
                        long now = event.getEventTime();
                        if (held >= REMOTE_LONG_PRESS_MS || (lastMenuUpMs > 0 && now - lastMenuUpMs <= 650L)) {
                            lastMenuUpMs = 0;
                            toggleInputTarget();
                        } else {
                            lastMenuUpMs = now;
                            toggleHudFromRemote();
                        }
                    }
                    return true;
                }
                if (!inputToPc) return super.dispatchKeyEvent(event);
                int dx = 0, dy = 0;
                switch (key) {
                    case KeyEvent.KEYCODE_DPAD_UP: dy = -36; break;
                    case KeyEvent.KEYCODE_DPAD_DOWN: dy = 36; break;
                    case KeyEvent.KEYCODE_DPAD_LEFT: dx = -36; break;
                    case KeyEvent.KEYCODE_DPAD_RIGHT: dx = 36; break;
                }
                if (dx != 0 || dy != 0) {
                    if (action == KeyEvent.ACTION_DOWN) sendRemoteMove(dx, dy);
                    return true;
                }
                if (key == KeyEvent.KEYCODE_DPAD_CENTER || key == KeyEvent.KEYCODE_BUTTON_A) {
                    if (action == KeyEvent.ACTION_UP) {
                        long held = event.getEventTime() - event.getDownTime();
                        if (held >= REMOTE_LONG_PRESS_MS) toggleHudFromRemote();
                        else sendRemoteClick("left");
                    }
                    return true;
                }
                if (key == KeyEvent.KEYCODE_BACK) {
                    if (action == KeyEvent.ACTION_UP) {
                        long held = event.getEventTime() - event.getDownTime();
                        if (held >= REMOTE_LONG_PRESS_MS) onBackPressed();
                        else sendRemoteClick("right");
                    }
                    return true;
                }
                if (isModifierKey(key)) return true;
                int vk = vkFromKeyCode(key);
                if (vk != 0) {
                    if (action == KeyEvent.ACTION_DOWN) {
                        sendRemoteVk(vk, modsFromMetaState(event.getMetaState()));
                    }
                    return true;
                }
            } else if (action == KeyEvent.ACTION_UP) {
                if (key == KeyEvent.KEYCODE_DPAD_CENTER || key == KeyEvent.KEYCODE_ENTER
                        || key == KeyEvent.KEYCODE_SPACE || key == KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE
                        || key == KeyEvent.KEYCODE_MENU || key == KeyEvent.KEYCODE_NUMPAD_ENTER
                        || key == KeyEvent.KEYCODE_BUTTON_A) {
                    toggleHudFromRemote();
                    return true;
                }
            }
        }
        return super.dispatchKeyEvent(event);
    }

    private boolean inputControlActive() {
        return uiState == STATE_STREAMING && currentInfo != null && currentInfo.allowInput && session != null;
    }

    private void toggleHudFromRemote() {
        if (hudOverlay.getVisibility() == View.VISIBLE) hideHud();
        else showHudAndScheduleHide();
    }

    private static boolean isModifierKey(int key) {
        return key == KeyEvent.KEYCODE_SHIFT_LEFT || key == KeyEvent.KEYCODE_SHIFT_RIGHT
                || key == KeyEvent.KEYCODE_CTRL_LEFT || key == KeyEvent.KEYCODE_CTRL_RIGHT
                || key == KeyEvent.KEYCODE_ALT_LEFT || key == KeyEvent.KEYCODE_ALT_RIGHT
                || key == KeyEvent.KEYCODE_META_LEFT || key == KeyEvent.KEYCODE_META_RIGHT;
    }

    private static int modsFromMetaState(int meta) {
        int mods = 0;
        if ((meta & KeyEvent.META_CTRL_ON) != 0) mods |= 1;
        if ((meta & KeyEvent.META_ALT_ON) != 0) mods |= 2;
        if ((meta & KeyEvent.META_SHIFT_ON) != 0) mods |= 4;
        if ((meta & KeyEvent.META_META_ON) != 0) mods |= 8;
        return mods;
    }

    private static int vkFromKeyCode(int key) {
        if (key >= KeyEvent.KEYCODE_A && key <= KeyEvent.KEYCODE_Z) {
            return 0x41 + (key - KeyEvent.KEYCODE_A);
        }
        if (key >= KeyEvent.KEYCODE_0 && key <= KeyEvent.KEYCODE_9) {
            return 0x30 + (key - KeyEvent.KEYCODE_0);
        }
        if (key >= KeyEvent.KEYCODE_F1 && key <= KeyEvent.KEYCODE_F12) {
            return 0x70 + (key - KeyEvent.KEYCODE_F1);
        }
        if (key >= KeyEvent.KEYCODE_NUMPAD_0 && key <= KeyEvent.KEYCODE_NUMPAD_9) {
            return 0x60 + (key - KeyEvent.KEYCODE_NUMPAD_0);
        }
        switch (key) {
            case KeyEvent.KEYCODE_SPACE: return 0x20;
            case KeyEvent.KEYCODE_ENTER:
            case KeyEvent.KEYCODE_NUMPAD_ENTER: return 0x0D;
            case KeyEvent.KEYCODE_TAB: return 0x09;
            case KeyEvent.KEYCODE_DEL: return 0x08;
            case KeyEvent.KEYCODE_ESCAPE: return 0x1B;
            case KeyEvent.KEYCODE_FORWARD_DEL: return 0x2E;
            case KeyEvent.KEYCODE_INSERT: return 0x2D;
            case KeyEvent.KEYCODE_MOVE_HOME: return 0x24;
            case KeyEvent.KEYCODE_MOVE_END: return 0x23;
            case KeyEvent.KEYCODE_PAGE_UP: return 0x21;
            case KeyEvent.KEYCODE_PAGE_DOWN: return 0x22;
            case KeyEvent.KEYCODE_MINUS: return 0xBD;
            case KeyEvent.KEYCODE_EQUALS: return 0xBB;
            case KeyEvent.KEYCODE_LEFT_BRACKET: return 0xDB;
            case KeyEvent.KEYCODE_RIGHT_BRACKET: return 0xDD;
            case KeyEvent.KEYCODE_BACKSLASH: return 0xDC;
            case KeyEvent.KEYCODE_SEMICOLON: return 0xBA;
            case KeyEvent.KEYCODE_APOSTROPHE: return 0xDE;
            case KeyEvent.KEYCODE_GRAVE: return 0xC0;
            case KeyEvent.KEYCODE_COMMA: return 0xBC;
            case KeyEvent.KEYCODE_PERIOD: return 0xBE;
            case KeyEvent.KEYCODE_SLASH: return 0xBF;
            case KeyEvent.KEYCODE_NUMPAD_DIVIDE: return 0x6F;
            case KeyEvent.KEYCODE_NUMPAD_MULTIPLY: return 0x6A;
            case KeyEvent.KEYCODE_NUMPAD_SUBTRACT: return 0x6D;
            case KeyEvent.KEYCODE_NUMPAD_ADD: return 0x6B;
            case KeyEvent.KEYCODE_NUMPAD_DOT: return 0x6E;
            case KeyEvent.KEYCODE_CAPS_LOCK: return 0x14;
            case KeyEvent.KEYCODE_MEDIA_PLAY_PAUSE: return 0xB3;
            case KeyEvent.KEYCODE_MEDIA_NEXT: return 0xB0;
            case KeyEvent.KEYCODE_MEDIA_PREVIOUS: return 0xB1;
            case KeyEvent.KEYCODE_MEDIA_STOP: return 0xB2;
            default: return 0;
        }
    }

    private void sendRemoteJson(String json) {
        StreamSession s = session;
        if (s != null) s.sendInputRaw(json);
    }

    private void sendRemoteMove(int dx, int dy) {
        sendRemoteJson(String.format(Locale.US,
                "{\"type\":\"input\",\"action\":\"move\",\"dx\":%d,\"dy\":%d}", dx, dy));
    }

    private void sendRemoteMoveAbs(float nx, float ny) {
        sendRemoteJson(String.format(Locale.US,
                "{\"type\":\"input\",\"action\":\"move_abs\",\"x\":%.5f,\"y\":%.5f}",
                Math.max(0f, Math.min(1f, nx)), Math.max(0f, Math.min(1f, ny))));
    }

    private void sendRemoteButton(String button, boolean down) {
        sendRemoteJson("{\"type\":\"input\",\"action\":\"button\",\"button\":\"" + button
                + "\",\"down\":" + (down ? "true" : "false") + "}");
    }

    private void sendRemoteClick(String button) {
        sendRemoteJson("{\"type\":\"input\",\"action\":\"click\",\"button\":\"" + button + "\"}");
    }

    private void sendRemoteVk(int vk, int mods) {
        sendRemoteJson(String.format(Locale.US,
                "{\"type\":\"input\",\"action\":\"vk\",\"vk\":%d,\"mods\":%d}", vk, mods));
    }

    private void sendRemoteWheel(int delta, boolean horizontal) {
        sendRemoteJson(String.format(Locale.US,
                "{\"type\":\"input\",\"action\":\"%s\",\"delta\":%d}",
                horizontal ? "hwheel" : "wheel", delta));
    }

    private static String mouseButtonName(int button) {
        switch (button) {
            case MotionEvent.BUTTON_PRIMARY: return "left";
            case MotionEvent.BUTTON_SECONDARY: return "right";
            case MotionEvent.BUTTON_TERTIARY: return "middle";
            default: return null;
        }
    }

    @Override
    public boolean dispatchGenericMotionEvent(MotionEvent ev) {
        if (inputControlActive() && inputToPc
                && (ev.getSource() & InputDevice.SOURCE_MOUSE) == InputDevice.SOURCE_MOUSE) {
            int action = ev.getActionMasked();
            int w = Math.max(1, surfaceView.getWidth());
            int h = Math.max(1, surfaceView.getHeight());
            if (action == MotionEvent.ACTION_HOVER_MOVE || action == MotionEvent.ACTION_MOVE
                    || action == MotionEvent.ACTION_BUTTON_PRESS
                    || action == MotionEvent.ACTION_BUTTON_RELEASE) {
                sendRemoteMoveAbs(ev.getX(0) / w, ev.getY(0) / h);
            }
            if (action == MotionEvent.ACTION_BUTTON_PRESS || action == MotionEvent.ACTION_BUTTON_RELEASE) {
                String name = mouseButtonName(ev.getActionButton());
                if (name != null) sendRemoteButton(name, action == MotionEvent.ACTION_BUTTON_PRESS);
                return true;
            }
            if (action == MotionEvent.ACTION_SCROLL) {
                float v = ev.getAxisValue(MotionEvent.AXIS_VSCROLL);
                float hscroll = ev.getAxisValue(MotionEvent.AXIS_HSCROLL);
                int dv = Math.round(v * 120f);
                int dh = Math.round(hscroll * 120f);
                if (dv != 0) sendRemoteWheel(Math.max(-2400, Math.min(2400, dv)), false);
                if (dh != 0) sendRemoteWheel(Math.max(-2400, Math.min(2400, dh)), true);
                return true;
            }
            if (action == MotionEvent.ACTION_HOVER_MOVE || action == MotionEvent.ACTION_MOVE) return true;
        }
        return super.dispatchGenericMotionEvent(ev);
    }

    @Override
    public boolean dispatchTouchEvent(MotionEvent ev) {
        int action = ev.getActionMasked();
        if (uiState == STATE_STREAMING && currentInfo != null && currentInfo.allowInput
                && isTouchDevice()) {
            if (action == MotionEvent.ACTION_DOWN) {
                touchPillGesture = isPointInside(touchModePill, ev);
            }
            if (touchPillGesture) {
                if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL)
                    touchPillGesture = false;
                return super.dispatchTouchEvent(ev);
            }
        }
        if (inputControlActive() && hudOverlay.getVisibility() != View.VISIBLE) {
            if (!inputToPc) return super.dispatchTouchEvent(ev);
            int w = Math.max(1, surfaceView.getWidth());
            int h = Math.max(1, surfaceView.getHeight());
            switch (action) {
                case MotionEvent.ACTION_DOWN:
                    touchMulti = false;
                    touchDragging = false;
                    touchMouseDown = false;
                    touchStartX = ev.getX();
                    touchStartY = ev.getY();
                    sendRemoteMoveAbs(touchStartX / w, touchStartY / h);
                    return true;
                case MotionEvent.ACTION_POINTER_DOWN:
                    touchMulti = true;
                    if (touchMouseDown) {
                        sendRemoteButton("left", false);
                        touchMouseDown = false;
                    }
                    touchDragging = false;
                    return true;
                case MotionEvent.ACTION_MOVE:
                    if (touchMulti || ev.getPointerCount() > 1) return true;
                    float dx = ev.getX() - touchStartX;
                    float dy = ev.getY() - touchStartY;
                    if (!touchDragging && dx * dx + dy * dy > TOUCH_DRAG_SLOP * TOUCH_DRAG_SLOP) {
                        touchDragging = true;
                        touchMouseDown = true;
                        sendRemoteButton("left", true);
                    }
                    sendRemoteMoveAbs(ev.getX() / w, ev.getY() / h);
                    return true;
                case MotionEvent.ACTION_POINTER_UP:
                    touchMulti = true;
                    return true;
                case MotionEvent.ACTION_UP:
                    if (touchMulti) {
                        touchMulti = false;
                        toggleHudFromRemote();
                    } else if (touchMouseDown) {
                        sendRemoteButton("left", false);
                    } else {
                        sendRemoteMoveAbs(ev.getX() / w, ev.getY() / h);
                        sendRemoteClick("left");
                    }
                    touchDragging = false;
                    touchMouseDown = false;
                    return true;
                case MotionEvent.ACTION_CANCEL:
                    if (touchMouseDown) sendRemoteButton("left", false);
                    touchMulti = false;
                    touchDragging = false;
                    touchMouseDown = false;
                    return true;
            }
        }
        return super.dispatchTouchEvent(ev);
    }

    @Override
    public void onBackPressed() {
        if (uiState == STATE_STREAMING) {
            cleanupSession();
            currentInfo = null;
            uiState = STATE_DISCOVERY;
            showOverlayOnly(STATE_DISCOVERY);
            scanStatus.setTextColor(getColor(R.color.accent));
            scanStatus.setText(R.string.scanning);
            emptyHint.setVisibility(View.VISIBLE);
            startDiscovery();
            manualButton.postDelayed(manualButton::requestFocus, 250);
        } else if (uiState == STATE_CONNECTING) {
            cancelAndReturnToDiscovery();
        } else {
            super.onBackPressed();
        }
    }

    private void acquireWifiLock() {
        releaseWifiLock();
        try {
            WifiManager wm = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
            if (wm != null) {
                wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "tvshow-stream");
                wifiLock.setReferenceCounted(false);
                wifiLock.acquire();
            }
        } catch (Exception e) {
            Log.w(TAG, "Unable to acquire high-performance Wi-Fi lock", e);
        }
    }

    private void releaseWifiLock() {
        WifiManager.WifiLock lock = wifiLock;
        wifiLock = null;
        if (lock != null) {
            try {
                if (lock.isHeld()) lock.release();
            } catch (Exception ignored) {
            }
        }
    }

    private void applyImmersiveMode() {
        Window window = getWindow();
        window.setStatusBarColor(Color.TRANSPARENT);
        window.setNavigationBarColor(Color.TRANSPARENT);
        window.getDecorView().setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                        | View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                        | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION);
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus) applyImmersiveMode();
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    private void checkForUpdate() {
        if (uiState != STATE_DISCOVERY) return;
        final String host = normalizeHostExtra(prefs.getString(PREF_LAST_HOST, ""));
        if (host == null) {
            Toast.makeText(this, "请先连接一次电脑，再检查更新", Toast.LENGTH_LONG).show();
            return;
        }
        updateButton.setEnabled(false);
        updateButton.setText("检查更新中…");
        int httpPort = prefs.getInt(PREF_LAST_HTTP_PORT, UpdateClient.DEFAULT_HTTP_PORT);
        if (httpPort < 1 || httpPort > 65535) httpPort = UpdateClient.DEFAULT_HTTP_PORT;
        final int updatePort = httpPort;
        UpdateClient.checkAsync(this, host, updatePort, (info, error) -> {
            if (isFinishing()) return;
            updateButton.setEnabled(true);
            updateButton.setText(R.string.check_update);
            if (error != null) {
                Toast.makeText(this, "检查更新失败：" + error, Toast.LENGTH_LONG).show();
                return;
            }
            int current = UpdateClient.installedVersionCode(this);
            if (info.versionCode <= current) {
                Toast.makeText(this, "已是最新版本（" + UpdateClient.installedVersionName(this) + "）",
                        Toast.LENGTH_SHORT).show();
                return;
            }
            new AlertDialog.Builder(this)
                    .setTitle("发现新版本")
                    .setMessage("当前：" + UpdateClient.installedVersionName(this) + "（" + current + "）\n"
                            + "新版：" + info.versionName + "（" + info.versionCode + "）\n\n"
                            + "将通过加密连接从 " + host + ":" + updatePort + " 下载并校验 SHA-256，然后打开系统安装确认。")
                    .setPositiveButton("下载并更新", (dialog, which) -> startUpdate(host, updatePort, info))
                    .setNegativeButton("以后再说", null)
                    .show();
        });
    }

    private void startUpdate(final String host, final int httpPort, final UpdateClient.UpdateInfo info) {
        if (Build.VERSION.SDK_INT >= 26 && !getPackageManager().canRequestPackageInstalls()) {
            new AlertDialog.Builder(this)
                    .setTitle("需要安装权限")
                    .setMessage("请开启“允许来自此来源的应用 / 安装未知应用”，然后返回再次点击“检查更新”。")
                    .setPositiveButton("去设置", (dialog, which) -> {
                        try {
                            startActivity(new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                                    Uri.parse("package:" + getPackageName())));
                        } catch (Exception e) {
                            Toast.makeText(this, "无法打开安装权限设置：" + e.getMessage(),
                                    Toast.LENGTH_LONG).show();
                        }
                    })
                    .setNegativeButton("取消", null)
                    .show();
            return;
        }
        updateButton.setEnabled(false);
        updateButton.setText("下载更新中…");
        new Thread(() -> {
            String error = null;
            File apk = null;
            try {
                apk = UpdateClient.download(getApplicationContext(), host, httpPort, info);
            } catch (Throwable t) {
                error = t.getMessage() == null ? t.toString() : t.getMessage();
            }
            final String err = error;
            final File file = apk;
            runOnUiThread(() -> {
                if (isFinishing()) return;
                updateButton.setEnabled(true);
                updateButton.setText(R.string.check_update);
                if (err != null) {
                    Toast.makeText(this, "下载更新失败：" + err, Toast.LENGTH_LONG).show();
                    return;
                }
                try {
                    UpdateClient.installApk(this, file);
                    Toast.makeText(this, "已提交系统安装，请在电视上确认更新", Toast.LENGTH_LONG).show();
                } catch (Throwable t) {
                    Toast.makeText(this, "无法启动安装：" + t.getMessage(), Toast.LENGTH_LONG).show();
                }
            });
        }, "TVShow-UpdateDownload").start();
    }

    // ---------------------------------------------------------------------
    // SurfaceHolder.Callback
    // ---------------------------------------------------------------------

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        surfaceHolder = holder;
        surfaceReady = true;
        StreamSession s = session;
        if (s != null && holder.getSurface() != null && holder.getSurface().isValid()) {
            s.setSurface(holder.getSurface());
        }
        Log.i(TAG, "Surface created");
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        surfaceHolder = holder;
        surfaceReady = true;
        Log.i(TAG, "Surface changed " + width + "x" + height);
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        surfaceReady = false;
        if (uiState == STATE_STREAMING || uiState == STATE_CONNECTING) {
            // The decoder is bound to this surface; end the session cleanly.
            cleanupSession();
            uiState = STATE_DISCOVERY;
            currentInfo = null;
            showOverlayOnly(STATE_DISCOVERY);
            returningFromBackground = true;
            if (discovery != null) discovery.stop();
            scanStatus.setText(R.string.scanning);
            scanStatus.setTextColor(getColor(R.color.accent));
        }
        Log.i(TAG, "Surface destroyed");
    }
}
