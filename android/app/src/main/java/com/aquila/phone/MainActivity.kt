package com.aquila.phone

import android.Manifest
import android.annotation.SuppressLint
import android.content.Context
import android.content.Intent
import android.graphics.Color
import android.graphics.Typeface
import android.net.Uri
import android.net.http.SslCertificate
import android.net.http.SslError
import android.os.Build
import android.os.Bundle
import android.text.InputType
import android.view.Gravity
import android.view.View
import android.view.ViewGroup
import android.webkit.JavascriptInterface
import android.webkit.SslErrorHandler
import android.webkit.ValueCallback
import android.webkit.WebChromeClient
import android.webkit.WebResourceError
import android.webkit.WebResourceRequest
import android.webkit.WebView
import android.webkit.WebViewClient
import android.widget.Button
import android.widget.EditText
import android.widget.FrameLayout
import android.widget.ImageView
import android.widget.LinearLayout
import android.widget.ProgressBar
import android.widget.TextView
import android.widget.Toast
import android.os.Handler
import android.os.Looper
import android.os.SystemClock
import android.view.MotionEvent
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.fragment.app.FragmentActivity
import androidx.activity.OnBackPressedCallback
import androidx.activity.result.contract.ActivityResultContracts
import com.google.mlkit.vision.barcode.common.Barcode
import com.google.mlkit.vision.codescanner.GmsBarcodeScannerOptions
import com.google.mlkit.vision.codescanner.GmsBarcodeScanning
import java.io.ByteArrayInputStream
import java.security.cert.CertificateFactory
import java.security.cert.X509Certificate
import kotlin.concurrent.thread

/**
 * The Aquila app: pairs with Aquila on your laptop (by scanning its QR code), finds it at home or through Tailscale,
 * and shows Aquila's phone pages (served by the laptop itself, so they always match it).
 */
class MainActivity : FragmentActivity() {

    private lateinit var root: FrameLayout
    private lateinit var lockLayer: FrameLayout
    private var locked = false
    private var asking = false
    private var lastTouch = SystemClock.elapsedRealtime()
    private val idle = Handler(Looper.getMainLooper())
    private var web: WebView? = null
    private var pairing: Pairing? = null
    private var host: String? = null
    private var pendingGo: String? = null
    private var fileCallback: ValueCallback<Array<Uri>>? = null
    private var connecting = false

    private val pickImage = registerForActivityResult(ActivityResultContracts.GetContent()) { uri ->
        fileCallback?.onReceiveValue(if (uri != null) arrayOf(uri) else null)
        fileCallback = null
    }

    private val askNotify = registerForActivityResult(ActivityResultContracts.RequestPermission()) { }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        root = FrameLayout(this).apply { setBackgroundColor(BG) }
        lockLayer = FrameLayout(this).apply { setBackgroundColor(BG); visibility = View.GONE; isClickable = true }
        setContentView(FrameLayout(this).apply {
            addView(root, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
            addView(lockLayer, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        })
        hideFromRecents()
        pendingGo = intent?.getStringExtra("go")
        onBackPressedDispatcher.addCallback(this, object : OnBackPressedCallback(true) {
            override fun handleOnBackPressed() {
                if (locked) { finish(); return }
                val w = web
                if (w != null && w.visibility == View.VISIBLE && w.canGoBack()) w.goBack() else finish()
            }
        })
        pairing = Link.load(this)
        if (pairing == null) showPairing() else connect()
    }

    override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        val go = intent.getStringExtra("go") ?: return
        val w = web
        if (w != null && host != null) w.evaluateJavascript("location.hash=" + jsString(go), null) else pendingGo = go
    }

    override fun onResume() {
        super.onResume()
        // The page runs again only while the app is on screen (see onPause).
        web?.onResume()
        web?.resumeTimers()
        getSharedPreferences("aquila", Context.MODE_PRIVATE).edit().putBoolean("foreground", true).apply()
        // Closed or away for 15 minutes or more: ask for the fingerprint or PIN again.
        if (!locked && Lock.enabled(this) && Link.load(this) != null && System.currentTimeMillis() - Lock.lastActive(this) >= Lock.AFTER_MS) lock(true)
        lastTouch = SystemClock.elapsedRealtime()
        idle.removeCallbacks(idleCheck)
        idle.postDelayed(idleCheck, 30_000)
        val p = pairing ?: return
        val h = host ?: return
        // Back to the front: still the same way to the laptop? (Wi-Fi may have changed to mobile data.)
        thread {
            val ok = try { Link.get(p, h, "/ping", 2500) != null } catch (e: Exception) { false }
            runOnUiThread {
                if (ok) web?.evaluateJavascript("window.aquilaResume&&aquilaResume()", null) else connect()
            }
        }
    }

    override fun onPause() {
        super.onPause()
        // In the background the page must stop: its timers kept asking the laptop for news every few seconds,
        // which kept the phone's radio awake and drained the battery. Notifications come from NotifyWorker instead.
        web?.onPause()
        web?.pauseTimers()
        idle.removeCallbacks(idleCheck)
        if (!locked) Lock.touch(this)
        getSharedPreferences("aquila", Context.MODE_PRIVATE).edit()
            .putBoolean("foreground", false)
            .putLong("since", System.currentTimeMillis())
            .apply()
    }

    // ---------------- Lock ----------------

    override fun dispatchTouchEvent(ev: MotionEvent): Boolean {
        lastTouch = SystemClock.elapsedRealtime()
        return super.dispatchTouchEvent(ev)
    }

    /** Open but untouched for 15 minutes: lock. */
    private val idleCheck = object : Runnable {
        override fun run() {
            if (!locked && Lock.enabled(this@MainActivity) && pairing != null && SystemClock.elapsedRealtime() - lastTouch >= Lock.AFTER_MS) lock(true)
            idle.postDelayed(this, 30_000)
        }
    }

    private fun hideFromRecents() {
        if (Build.VERSION.SDK_INT >= 33) setRecentsScreenshotEnabled(!Lock.enabled(this))
    }

    private fun authenticators() =
        if (Build.VERSION.SDK_INT >= 30) BiometricManager.Authenticators.BIOMETRIC_STRONG or BiometricManager.Authenticators.DEVICE_CREDENTIAL
        else BiometricManager.Authenticators.BIOMETRIC_WEAK or BiometricManager.Authenticators.DEVICE_CREDENTIAL

    /** Whether the phone's own lock (fingerprint, face, or the phone's PIN/pattern) can be used. */
    private fun phoneLockWorks() = BiometricManager.from(this).canAuthenticate(authenticators()) == BiometricManager.BIOMETRIC_SUCCESS

    private fun lock(ask: Boolean) {
        locked = true
        lockLayer.removeAllViews()
        val box = column()
        box.addView(logo())
        box.addView(text("Aquila is locked", 22f, bold = true, top = 18))
        val usePhone = phoneLockWorks() && !Lock.hasPin(this)
        box.addView(text(if (usePhone) "Unlock with your fingerprint, face or the phone's PIN." else if (Lock.hasPin(this)) "Type your Aquila PIN." else "This phone has no screen lock, so Aquila uses its own PIN. Choose one (4 to 8 digits).", 15f, top = 10, color = MUTED))
        if (usePhone) {
            box.addView(button("Unlock", primary = true, top = 28) { askPhone() })
        } else {
            pinField(box, setting = !Lock.hasPin(this))
        }
        lockLayer.addView(box, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        lockLayer.visibility = View.VISIBLE
        if (ask && usePhone) lockLayer.post { askPhone() }
    }

    private fun unlock() {
        locked = false
        asking = false
        lockLayer.visibility = View.GONE
        lockLayer.removeAllViews()
        lastTouch = SystemClock.elapsedRealtime()
        Lock.touch(this)
    }

    private fun askPhone() {
        if (asking || !locked) return
        asking = true
        val prompt = BiometricPrompt(this, ContextCompat.getMainExecutor(this), object : BiometricPrompt.AuthenticationCallback() {
            override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) = unlock()

            override fun onAuthenticationError(code: Int, message: CharSequence) {
                asking = false
                if (code == BiometricPrompt.ERROR_NO_DEVICE_CREDENTIAL || code == BiometricPrompt.ERROR_NO_BIOMETRICS || code == BiometricPrompt.ERROR_HW_NOT_PRESENT) lock(false)
            }
        })
        val info = BiometricPrompt.PromptInfo.Builder()
            .setTitle("Unlock Aquila")
            .setSubtitle(pairing?.name ?: "")
            .setAllowedAuthenticators(authenticators())
            .build()
        try { prompt.authenticate(info) } catch (e: Exception) { asking = false }
    }

    private fun pinField(box: LinearLayout, setting: Boolean) {
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD
            setTextColor(Color.WHITE)
            setHintTextColor(MUTED)
            hint = if (setting) "New PIN" else "PIN"
            gravity = Gravity.CENTER
            textSize = 22f
        }
        box.addView(input, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(20) })
        val again = if (setting) EditText(this).apply {
            inputType = InputType.TYPE_CLASS_NUMBER or InputType.TYPE_NUMBER_VARIATION_PASSWORD
            setTextColor(Color.WHITE)
            setHintTextColor(MUTED)
            hint = "The same PIN again"
            gravity = Gravity.CENTER
            textSize = 22f
        }.also { box.addView(it, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(10) }) } else null
        box.addView(button(if (setting) "Set PIN and unlock" else "Unlock", primary = true, top = 20) {
            val pin = input.text.toString()
            if (setting) {
                when {
                    pin.length !in 4..8 -> Toast.makeText(this, "Use 4 to 8 digits.", Toast.LENGTH_LONG).show()
                    pin != again?.text.toString() -> Toast.makeText(this, "The two PINs aren't the same.", Toast.LENGTH_LONG).show()
                    else -> { Lock.setPin(this, pin); unlock() }
                }
            } else {
                val wait = Lock.waitMs(this)
                when {
                    wait > 0 -> Toast.makeText(this, "Too many tries. Wait ${(wait + 999) / 1000} seconds.", Toast.LENGTH_LONG).show()
                    Lock.checkPin(this, pin) -> unlock()
                    else -> { input.setText(""); Toast.makeText(this, "That PIN isn't right.", Toast.LENGTH_SHORT).show() }
                }
            }
        })
        if (!setting && phoneLockWorks()) box.addView(button("Use fingerprint or phone PIN", top = 12) { askPhone() })
    }

    // ---------------- Pairing ----------------

    private fun showPairing(message: String? = null) {
        web?.visibility = View.GONE
        val box = column()
        box.addView(logo())
        box.addView(text("Connect to Aquila", 24f, bold = true, top = 18))
        box.addView(text(message ?: "On the laptop, open Aquila › Settings › Your phone and switch the phone link on. A code appears there. Scan it with this phone.", 15f, top = 10, color = MUTED))
        box.addView(button("Scan the code", primary = true, top = 28) { scan() })
        box.addView(button("Type the code instead", top = 12) { typeCode() })
        if (Link.load(this) != null) box.addView(button("Cancel", top = 12) { pairing = Link.load(this); connect() })
        show(box)
    }

    private fun scan() {
        val options = GmsBarcodeScannerOptions.Builder().setBarcodeFormats(Barcode.FORMAT_QR_CODE).build()
        GmsBarcodeScanning.getClient(this, options).startScan()
            .addOnSuccessListener { code -> paired(code.rawValue ?: "") }
            .addOnFailureListener { e -> Toast.makeText(this, "The scanner couldn't start: ${e.message}. Use Type the code instead.", Toast.LENGTH_LONG).show() }
    }

    private fun typeCode() {
        val box = column()
        box.addView(text("Type the code", 22f, bold = true))
        box.addView(text("On the laptop, under the QR code, press Copy the code, send it to yourself, and paste it here.", 15f, top = 10, color = MUTED))
        val input = EditText(this).apply {
            inputType = InputType.TYPE_CLASS_TEXT or InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS or InputType.TYPE_TEXT_FLAG_MULTI_LINE
            setTextColor(Color.WHITE)
            setHintTextColor(MUTED)
            hint = "aquila:…"
            minLines = 3
        }
        box.addView(input, LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(16) })
        box.addView(button("Connect", primary = true, top = 20) { paired(input.text.toString()) })
        box.addView(button("Back", top = 12) { showPairing() })
        show(box)
    }

    private fun paired(code: String) {
        val p = Pairing.parse(code)
        if (p == null) {
            Toast.makeText(this, "That isn't an Aquila code.", Toast.LENGTH_LONG).show()
            return
        }
        Link.save(this, p)
        pairing = p
        host = null
        getSharedPreferences("aquila", Context.MODE_PRIVATE).edit().putLong("since", System.currentTimeMillis()).apply()
        NotifyWorker.channel(this)
        NotifyWorker.schedule(this)
        if (Build.VERSION.SDK_INT >= 33) askNotify.launch(Manifest.permission.POST_NOTIFICATIONS)
        connect()
    }

    // ---------------- Connecting ----------------

    private fun connect() {
        val p = pairing ?: return showPairing()
        if (connecting) return
        connecting = true
        web?.visibility = View.GONE
        val box = column()
        box.addView(logo())
        box.addView(text("Finding ${p.name}…", 18f, top = 18))
        box.addView(ProgressBar(this).apply { isIndeterminate = true }, LinearLayout.LayoutParams(dp(40), dp(40)).apply { topMargin = dp(18); gravity = Gravity.CENTER_HORIZONTAL })
        show(box)
        NotifyWorker.schedule(this)
        thread {
            val found = try { Link.find(this, p) } catch (e: Exception) { null }
            runOnUiThread {
                connecting = false
                if (found == null) offline(p) else open(p, found)
            }
        }
    }

    private fun offline(p: Pairing) {
        host = null
        val box = column()
        box.addView(logo())
        box.addView(text("Can't reach ${p.name}", 22f, bold = true, top = 18))
        box.addView(text("Is the laptop on with Aquila open, and the phone link switched on?\n\nAt home: is this phone on the same Wi-Fi?\nAway: is Tailscale switched on, on this phone and on the laptop?", 15f, top = 10, color = MUTED))
        box.addView(button("Try again", primary = true, top = 28) { connect() })
        box.addView(button("Pair again", top = 12) { showPairing() })
        show(box)
    }

    @SuppressLint("SetJavaScriptEnabled")
    private fun open(p: Pairing, found: String) {
        host = found
        val w = web ?: WebView(this).also { view ->
            web = view
            view.setBackgroundColor(BG)
            view.settings.javaScriptEnabled = true
            view.settings.domStorageEnabled = true
            view.settings.mediaPlaybackRequiresUserGesture = true
            view.addJavascriptInterface(Bridge(), "AquilaApp")
            view.webViewClient = Client()
            view.webChromeClient = object : WebChromeClient() {
                override fun onShowFileChooser(webView: WebView?, callback: ValueCallback<Array<Uri>>?, params: FileChooserParams?): Boolean {
                    fileCallback?.onReceiveValue(null)
                    fileCallback = callback
                    pickImage.launch("image/*")
                    return true
                }
            }
        }
        root.removeAllViews()
        root.addView(w, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
        w.visibility = View.VISIBLE
        val current = w.url
        val hash = pendingGo ?: current?.substringAfter('#', "")?.let { if (it.isEmpty()) null else "#$it" } ?: "#/chats"
        pendingGo = null
        w.loadUrl("https://${Link.bracket(found)}:${p.port}/login?t=${Uri.encode(p.token)}&go=" + Uri.encode("/$hash"))
    }

    private inner class Client : WebViewClient() {
        override fun onReceivedSslError(view: WebView?, handler: SslErrorHandler, error: SslError) {
            val fp = pairing?.fingerprint
            val cert = x509(error.certificate)
            if (fp != null && cert != null && Link.sha256(cert.encoded) == fp) handler.proceed() else handler.cancel()
        }

        override fun shouldOverrideUrlLoading(view: WebView?, request: WebResourceRequest): Boolean {
            val url = request.url
            val h = host ?: return false
            if (url.host == h || url.host == "[$h]") return false
            try { startActivity(Intent(Intent.ACTION_VIEW, url)) } catch (e: Exception) { }
            return true
        }

        override fun onReceivedError(view: WebView?, request: WebResourceRequest, error: WebResourceError) {
            if (request.isForMainFrame) pairing?.let { runOnUiThread { connect() } }
        }
    }

    private fun x509(c: SslCertificate?): X509Certificate? {
        if (c == null) return null
        if (Build.VERSION.SDK_INT >= 29) return c.x509Certificate
        return try {
            val bytes = SslCertificate.saveState(c).getByteArray("x509-certificate") ?: return null
            CertificateFactory.getInstance("X.509").generateCertificate(ByteArrayInputStream(bytes)) as X509Certificate
        } catch (e: Exception) {
            null
        }
    }

    /** What the pages can ask of the app. */
    private inner class Bridge {
        @JavascriptInterface
        fun unpaired() = runOnUiThread {
            Link.forget(this@MainActivity)
            pairing = null
            showPairing("The laptop doesn't know this phone any more (a new code was made). Scan the new code in Aquila › Settings › Your phone.")
        }

        @JavascriptInterface
        fun repair() = runOnUiThread { showPairing() }

        @JavascriptInterface
        fun reconnect() = runOnUiThread { connect() }

        /** {"enabled":true,"method":"phone"|"pin"} for the You page. */
        @JavascriptInterface
        fun lockState(): String {
            val c = this@MainActivity
            val method = if (Lock.hasPin(c)) "pin" else if (phoneLockWorks()) "phone" else "pin"
            return "{\"enabled\":${Lock.enabled(c)},\"method\":\"$method\"}"
        }

        @JavascriptInterface
        fun setLock(on: Boolean) = runOnUiThread {
            Lock.setEnabled(this@MainActivity, on)
            Lock.touch(this@MainActivity)
            hideFromRecents()
        }

        /** Forget the Aquila PIN (the phone's own lock is used, if it has one). */
        @JavascriptInterface
        fun forgetPin() = runOnUiThread { Lock.clearPin(this@MainActivity) }

        @JavascriptInterface
        fun lockNow() = runOnUiThread { if (Lock.enabled(this@MainActivity)) lock(true) }
    }

    // ---------------- Little view helpers ----------------

    private fun show(content: View) {
        web?.let { if (it.parent === root) root.removeView(it) }
        root.removeAllViews()
        web?.let { root.addView(it, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT)); it.visibility = View.GONE }
        root.addView(content, FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT))
    }

    private fun column() = LinearLayout(this).apply {
        orientation = LinearLayout.VERTICAL
        gravity = Gravity.CENTER
        setPadding(dp(28), dp(28), dp(28), dp(28))
        setBackgroundColor(BG)
    }

    private fun logo() = ImageView(this).apply {
        setImageResource(R.mipmap.ic_launcher)
        layoutParams = LinearLayout.LayoutParams(dp(96), dp(96)).apply { gravity = Gravity.CENTER_HORIZONTAL }
    }

    private fun text(s: String, size: Float, bold: Boolean = false, top: Int = 0, color: Int = Color.WHITE) = TextView(this).apply {
        text = s
        textSize = size
        setTextColor(color)
        gravity = Gravity.CENTER
        if (bold) typeface = Typeface.DEFAULT_BOLD
        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT).apply { topMargin = dp(top) }
    }

    private fun button(s: String, primary: Boolean = false, top: Int = 0, click: () -> Unit) = Button(this).apply {
        text = s
        isAllCaps = false
        textSize = 16f
        setTextColor(if (primary) Color.parseColor("#06211C") else Color.WHITE)
        background = android.graphics.drawable.GradientDrawable().apply {
            cornerRadius = dp(14).toFloat()
            setColor(if (primary) ACCENT else Color.parseColor("#18222D"))
        }
        setOnClickListener { click() }
        layoutParams = LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(52)).apply { topMargin = dp(top) }
    }

    private fun dp(v: Int) = (v * resources.displayMetrics.density).toInt()

    private fun jsString(s: String) = "'" + s.replace("\\", "\\\\").replace("'", "\\'") + "'"

    companion object {
        private val BG = Color.parseColor("#0B0F14")
        private val ACCENT = Color.parseColor("#74E0C6")
        private val MUTED = Color.parseColor("#A7B4C2")
    }
}
