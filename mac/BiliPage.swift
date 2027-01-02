// Read only public playback metadata from an isolated, nonpersistent WebKit page.
// This helper accepts no URLs or credentials. The caller validates each media URL.
import AppKit
import WebKit

let args = CommandLine.arguments
guard args.count == 3,
      args[1].range(of: #"\A(?:BV[0-9a-zA-Z]{10}|av[1-9][0-9]{0,17})\z"#, options: .regularExpression) != nil,
      let page = Int32(args[2]), page > 0, String(page) == args[2] else { exit(2) }

let app = NSApplication.shared
_ = app.setActivationPolicy(.accessory)

final class PublicPage: NSObject, WKNavigationDelegate {
    private let videoID: String
    private let page: Int32
    private var view: WKWebView!
    private var accepted = false
    private var generation = 0

    init(videoID: String, page: Int32) {
        self.videoID = videoID
        self.page = page
        super.init()
    }

    func load() {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        config.preferences.javaScriptCanOpenWindowsAutomatically = false
        config.mediaTypesRequiringUserActionForPlayback = .all
        view = WKWebView(frame: CGRect(x: 0, y: 0, width: 900, height: 600), configuration: config)
        view.navigationDelegate = self
        let query = page == 1 ? "" : "?p=\(page)"
        let url = URL(string: "https://m.bilibili.com/video/\(videoID)\(query)")!
        view.load(URLRequest(url: url, cachePolicy: .reloadIgnoringLocalCacheData, timeoutInterval: 23))
        DispatchQueue.main.asyncAfter(deadline: .now() + 25) { self.finish(5) }
    }

    private func trusted(_ url: URL?) -> Bool {
        guard let url = url, let parts = URLComponents(url: url, resolvingAgainstBaseURL: false),
              parts.scheme == "https", parts.port == nil || parts.port == 443,
              parts.user == nil, parts.password == nil,
              parts.host == "m.bilibili.com" || parts.host == "www.bilibili.com",
              parts.percentEncodedPath == "/video/\(videoID)" || parts.percentEncodedPath == "/video/\(videoID)/"
        else { return false }
        let values = (parts.queryItems ?? []).filter { $0.name == "p" }
        return values.isEmpty ? page == 1 : values.count == 1 && values[0].value == String(page)
    }

    private func finish(_ code: Int32, _ output: String? = nil, reason: String = "") -> Never {
        view.navigationDelegate = nil
        view.stopLoading()
        view = nil
        if let output = output {
            FileHandle.standardOutput.write(Data((output + "\n").utf8))
        } else {
            FileHandle.standardError.write(Data("BiliPage unavailable (\(code)) \(reason)\n".utf8))
        }
        exit(code)
    }

    func webView(_ webView: WKWebView, decidePolicyFor action: WKNavigationAction,
                 decisionHandler: @escaping (WKNavigationActionPolicy) -> Void) {
        guard action.targetFrame?.isMainFrame == true else { decisionHandler(.cancel); return }
        guard action.request.httpMethod == "GET", trusted(action.request.url) else {
            decisionHandler(.cancel)
            finish(3, reason: "navigation")
        }
        accepted = false
        generation += 1
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, decidePolicyFor response: WKNavigationResponse,
                 decisionHandler: @escaping (WKNavigationResponsePolicy) -> Void) {
        guard response.isForMainFrame, let http = response.response as? HTTPURLResponse,
              trusted(http.url), http.statusCode == 200, http.mimeType == "text/html" else {
            decisionHandler(.cancel)
            if response.isForMainFrame {
                let status = (response.response as? HTTPURLResponse)?.statusCode ?? 0
                finish(3, reason: "page HTTP \(status)")
            }
            return
        }
        accepted = true
        decisionHandler(.allow)
    }

    func webView(_ webView: WKWebView, didCommit navigation: WKNavigation!) {
        if accepted && trusted(webView.url) { inspect(generation) }
    }

    func webView(_ webView: WKWebView, didFailProvisionalNavigation navigation: WKNavigation!,
                 withError error: Error) { finish(3, reason: "load \((error as NSError).code)") }
    func webView(_ webView: WKWebView, didFail navigation: WKNavigation!,
                 withError error: Error) { finish(3, reason: "document \((error as NSError).code)") }
    func webViewWebContentProcessDidTerminate(_ webView: WKWebView) { finish(3, reason: "terminated") }

    private func inspect(_ attempt: Int) {
        guard accepted, attempt == generation, trusted(view.url) else { return }
        view.evaluateJavaScript(Self.extract) { value, error in
            guard self.accepted, attempt == self.generation, self.trusted(self.view.url) else { return }
            if let json = value as? String {
                if ["denied", "restricted", "page", "identity"].contains(json) {
                    self.finish(4, reason: json)
                }
                guard json.utf8.count <= 2_097_152,
                      let result = try? JSONSerialization.jsonObject(with: Data(json.utf8)) as? [String:Any],
                      let video = result["state"] as? [String:Any],
                      let current = video["p"] as? Int, current == Int(self.page),
                      result["play"] is [String:Any] else { self.finish(4, reason: "metadata") }
                if self.videoID.hasPrefix("BV") {
                    guard video["bvid"] as? String == self.videoID else { self.finish(4, reason: "BV") }
                } else {
                    guard String(describing: video["aid"] ?? "") == String(self.videoID.dropFirst(2)) else { self.finish(4, reason: "aid") }
                }
                self.finish(0, json)
            }
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.4) { self.inspect(attempt) }
        }
    }

    // Keep the viewer's profile, tokens outside playback URLs, comments, recommendations
    // and history out of the process pipe. This expression never executes caller input.
    private static let extract = #"""
        (() => {
            const root = window.__INITIAL_STATE__, play = window.__playinfo__;
            if (!root || !play) return null;
            const video = root.videoData, data = play.data;
            if (play.code === undefined || (play.code === 0 && !data)) return null;
            const deny = value => ![undefined, null, false, "false", 0, "0", ""].includes(value);
            if (play.code !== 0 || !data || Number(root.error?.code || 0) !== 0 ||
                [data.is_preview, data.need_login, data.needLogin, data.need_pay, data.drm_type, data.is_drm].some(deny)) return "denied";
            if (!video || !video.title || !video.bvid || !video.aid || !video.pages?.length) return null;
            if (video.state !== 0 || !video.rights || [video.is_private, video.is_upower_exclusive,
                video.is_upower_preview, video.rights.pay, video.rights.is_stein_gate,
                video.rights.ugc_pay, video.rights.only_vip_download].some(deny)) return "restricted";
            const page = Number(root.p || 1), current = video.pages[page - 1];
            if (!current || Number(current.page) !== page || !current.cid ||
                String(current.cid) !== String(root.cid)) return "page";
            if (root.bvid !== video.bvid || String(root.aid) !== String(video.aid)) return "identity";
            const take = (object, keys) => Object.fromEntries(keys.filter(k => object?.[k] !== undefined).map(k => [k,object[k]]));
            const state = take(video, ["bvid","aid","title","duration","videos","state","is_private",
                "is_upower_exclusive","is_upower_preview"]);
            state.p = page;
            state.cid = root.cid;
            state.rights = take(video.rights, ["download","pay","ugc_pay","is_stein_gate","no_reprint",
                "only_vip_download","no_share","no_background","is_cooperation"]);
            state.pages = video.pages.map(p => take(p, ["cid","page","part","duration"]));
            if (!(data.dash?.video?.length || data.durl?.length)) return null;
            const media = take(data, ["quality","timelength","format","video_codecid","is_preview","drm_type",
                "is_drm","need_login","needLogin","need_pay"]);
            const track = t => take(t, ["id","baseUrl","base_url","backupUrl","backup_url","bandwidth",
                "mimeType","mime_type","codecs","width","height","frameRate","frame_rate","codecid","drm_type","is_drm"]);
            if (data.dash) media.dash = {
                duration: data.dash.duration,
                video: (data.dash.video || []).map(track),
                audio: (data.dash.audio || []).map(track)
            };
            if (data.durl) {
                if (data.durl.some(d => deny(d.drm_type) || deny(d.is_drm))) return "denied";
                media.durl = data.durl.map(d => take(d, ["url","backup_url","length","order","size"]));
            }
            return JSON.stringify({state, play:{code:0, data:media}});
        })()
        """#
}

let request = PublicPage(videoID: args[1], page: page)
request.load()
app.run()
