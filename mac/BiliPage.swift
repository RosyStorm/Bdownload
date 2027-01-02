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
    private let playerURL: URL
    private var view: WKWebView!
    private var accepted = false
    private var generation = 0

    init(videoID: String, page: Int32) {
        self.videoID = videoID
        self.page = page
        let key = videoID.hasPrefix("BV") ? "bvid=\(videoID)" : "aid=\(videoID.dropFirst(2))"
        self.playerURL = URL(string: "https://player.bilibili.com/player.html?\(key)&page=\(page)")!
        super.init()
    }

    func load() {
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        config.preferences.javaScriptCanOpenWindowsAutomatically = false
        config.mediaTypesRequiringUserActionForPlayback = .audio
        view = WKWebView(frame: CGRect(x: 0, y: 0, width: 900, height: 600), configuration: config)
        view.navigationDelegate = self
        view.load(URLRequest(url: playerURL))
        DispatchQueue.main.asyncAfter(deadline: .now() + 25) { self.finish(5, reason: self.latest) }
    }

    private func trusted(_ url: URL?) -> Bool {
        // Only the exact player document for this clip and page can return metadata.
        return url?.absoluteString == playerURL.absoluteString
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

    private var latest = ""
    private func inspect(_ attempt: Int) {
        guard accepted, attempt == generation, trusted(view.url) else { return }
        view.evaluateJavaScript(Self.extract) { value, error in
            guard self.accepted, attempt == self.generation, self.trusted(self.view.url) else { return }
            if error != nil { self.latest = "script" }
            if let json = value as? String, json.range(of: #"^waiting [a-zA-Z0-9 ,]{1,200}$"#, options:.regularExpression) != nil {
                self.latest = json
            } else if let json = value as? String {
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
            const player = window.player;
            if (!player?.getManifest) return null;
            const root = player.getManifest();
            if (!root?.bvid || !root.aid || !root.cid) return "waiting manifest";
            if (root.seasonId || root.episodeId) return "restricted";
            const cache = window.__bdPublicData ??= Object.create(null);
            const read = (path, media) => {
                if (path in cache) return cache[path];
                for (const item of performance.getEntriesByType("resource")) {
                    const url = new URL(item.name);
                    if (url.origin !== "https://api.bilibili.com" || url.pathname !== path ||
                        url.username || url.password || !["fetch","xmlhttprequest"].includes(item.initiatorType)) continue;
                    const q = url.searchParams;
                    if (q.get("bvid") !== root.bvid && (q.get("aid") || q.get("avid")) !== String(root.aid)) continue;
                    if (media && q.get("cid") !== String(root.cid)) continue;
                    cache[path] = null;
                    fetch(url, {redirect:"error", credentials:"include"}).then(r => r.ok ? r.json() : {code:r.status})
                        .then(info => cache[path] = info).catch(() => cache[path] = {code:9999});
                    break;
                }
                return null;
            };
            const meta = read("/x/web-interface/wbi/view/detail", false);
            if (meta && meta.code !== 0) return "waiting meta " + Math.abs(Number(meta.code));
            const video = meta?.data?.View;
            const active = player.getMediaInfo?.()?.playUrl;
            const play = active?.dash ? {code:0,data:active} : read("/x/player/wbi/playurl", true);
            if (!video || !play) return "waiting " + [meta?.code ?? "meta",!!video,!!play,typeof active,
                Object.keys(active||{}).filter(k=>/^[a-zA-Z]+$/.test(k)).slice(0,9), ...Object.keys(cache).map(k=>k.includes("view")?"view":"play")].join(",");
            const data = play.data;
            if (play.code === undefined || (play.code === 0 && !data)) return null;
            const deny = value => ![undefined, null, false, "false", 0, "0", ""].includes(value);
            if (play.code !== 0 || !data || Number(root.error?.code || 0) !== 0) return "waiting play " + Math.abs(Number(play.code));
            if ([data.is_preview, data.need_login, data.needLogin, data.need_pay, data.drm_type, data.is_drm].some(deny)) return "denied";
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
