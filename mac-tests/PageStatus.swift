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
        DispatchQueue.main.asyncAfter(deadline: .now() + 10) { [weak self] in
            guard let self = self, self.name == name else { return }
            self.view.evaluateJavaScript("""
              (() => {
                const state = window.__INITIAL_STATE__ || {}, p = window.__playinfo__ || {};
                const data = p.data || p.result || p;
                const keys = node => Object.keys(node || {}).filter(x=>/^[a-zA-Z_]{1,30}$/.test(x)).slice(0,65);
                const fields = {}; for (const key of keys(state)) {
                    if (/video|detail|base|info|page|avid|bvid|archive|part|cid|epInfo/i.test(key)) {
                      fields[key] = keys(state[key]);
                    }
                }
                const host = u => {try{return new URL(u).hostname}catch{return ''}};
                const tracks = [...(data.dash?.audio || []),...(data.dash?.video || []),...(data.durl || [])];
                if (window.player && location.hostname === 'player.bilibili.com') {
                    const player = window.player;
                    const operations = [...Object.keys(player), ...Object.getOwnPropertyNames(Object.getPrototypeOf(player))].filter(k=>/^(get|is)[a-zA-Z]+$/.test(k));
                    const fields = {};
                    for (const name of ['getVideoInfo','getMediaInfo','getManifest','getState','getPlayInfo','getPlayerState','getVideoData','getPlayUrl','getCurrentVideo','getVideoMessage']) {
                      if (typeof player[name] !== 'function' || player[name].length) continue;
                      try { const result = player[name](); fields[name] = keys(result); } catch {}
                    }
                    const endpoints = performance.getEntriesByType('resource').map(r=>new URL(r.name)).filter(u=>u.hostname==='api.bilibili.com').map(u=>u.pathname).filter(v=>/^\\/[a-zA-Z/.0-9_-]{1,90}$/.test(v));
                    return JSON.stringify({operations,fields, endpoints:[...new Set(endpoints)].slice(0,30)});
                }
                return JSON.stringify({
                 host:location.hostname, state:keys(state), fields, play:keys(p), data:keys(data), code:p.code,
                 dash:keys(data.dash), first:keys(tracks[0]), mediaHosts:[...new Set(tracks.map(t=>host(t.baseUrl||t.base_url||t.url)))].slice(0,6),
                 n:tracks.length, video:keys(state.video?.videoData), detail:keys(state.video?.detail)
                });
              })()
              """) { result, err in
                  print("Schema \(name) \(result as? String ?? "unavailable")")
            }
        }
    }
    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        if response.isForMainFrame, let http = response.response as? HTTPURLResponse {
            status = http.statusCode
            let site = http.url?.host == "www.bilibili.com" ? "www" : http.url?.host == "m.bilibili.com" ? "m" : "other"
            print("Page \(name) \(site) \(status) slash=\(http.url?.absoluteString.hasSuffix("/") == true)")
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
