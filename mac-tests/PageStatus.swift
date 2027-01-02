// A transient, cookie-free WebKit view for comparing a public watch page and
// the official player. Emit status and availability only, never media links.
import AppKit
import WebKit

let app = NSApplication.shared
_ = app.setActivationPolicy(.accessory)
guard let id = ProcessInfo.processInfo.environment["BDOWNLOAD_BILI_LIVE"],
      id.range(of: "^BV[0-9a-zA-Z]{10}$", options: .regularExpression) != nil else { exit(2) }

final class Inspector: NSObject, WKNavigationDelegate {
    var name = "desktop"
    var status: Int = 0
    var view: WKWebView!
    var next: (() -> Void)?
    func inspect(_ url: String, _ name: String, _ next: @escaping () -> Void) {
        self.next = next
        self.name = name
        self.status = 0
        let config = WKWebViewConfiguration()
        config.websiteDataStore = WKWebsiteDataStore.nonPersistent()
        view = WKWebView(frame: CGRect(x: 0, y: 0, width: 900, height: 600), configuration: config)
        view.navigationDelegate = self
        view.load(URLRequest(url: URL(string:url)!))
        DispatchQueue.main.asyncAfter(deadline:.now() + 14) { [weak self] in
            guard let self = self, self.name == name else { return }
            self.view.evaluateJavaScript("""
                JSON.stringify({
                    playInfo: !!window.__playinfo__,
                    metadata: !!window.__INITIAL_STATE__,
                    playing: [...document.querySelectorAll('video')].some(v => v.duration > 0 && v.readyState > 0),
                    media: performance.getEntriesByType('resource').some(r => /\\.(m4s|mp4)\\b/.test(r.name)),
                    loginPage: location.hostname === 'passport.bilibili.com'
                })
                """) { result, err in
                print("WebKit \(name) status \(self.status) \(result as? String ?? "unavailable")")
                self.view.stopLoading()
                self.view.navigationDelegate = nil
                self.view = nil
                next()
            }
        }
    }
    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        if response.isForMainFrame, let http = response.response as? HTTPURLResponse {
            status = http.statusCode
        }
        decisionHandler(.allow)
    }
}
let checks = Inspector()
checks.inspect("https://www.bilibili.com/video/\(id)/", "desktop") {
    checks.inspect("https://player.bilibili.com/player.html?bvid=\(id)&page=1", "embedded") {
        checks.inspect("https://m.bilibili.com/video/\(id)", "mobile") { exit(0) }
    }
}
DispatchQueue.main.asyncAfter(deadline: .now() + 68) { exit(1) }
app.run()
