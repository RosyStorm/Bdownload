// Read only public playback metadata from an isolated, nonpersistent WebKit page.
// This helper accepts no URLs or credentials. The caller validates each media URL.
import AppKit
import WebKit

let args = CommandLine.arguments
guard args.count == 4, ["basic", "hd", "best"].contains(args[3]),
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
        config.userContentController.addUserScript(WKUserScript(source: Self.playerData, injectionTime: .atDocumentStart, forMainFrameOnly: true))
        config.preferences.javaScriptCanOpenWindowsAutomatically = false
        config.mediaTypesRequiringUserActionForPlayback = .audio
        view = WKWebView(frame: CGRect(x: 0, y: 0, width: 900, height: 600), configuration: config)
        view.navigationDelegate = self
        view.load(URLRequest(url: playerURL))
        DispatchQueue.main.asyncAfter(deadline: .now() + 25) {
            if self.latest == "waiting status" { self.finish(4, reason: "denied") }
            self.finish(5, reason: self.latest)
        }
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
            if let json = value as? String, ["waiting manifest", "waiting view", "waiting play", "waiting status"].contains(json) {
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

    // Keep the two public video responses the embedded player already loaded.
    // Only the separate quality check below makes a supplementary request.
    private static let playerData = #"""
        (() => {
            if (location.origin !== "https://player.bilibili.com" || location.pathname !== "/player.html") return;
            const records = Object.create(null);
            Object.defineProperty(window, "__bdPublicData", {value: records});
            function match(raw) {
                try {
                    const url = new URL(raw);
                    if (url.origin !== "https://api.bilibili.com" || url.username || url.password) return null;
                    const view = url.pathname === "/x/web-interface/wbi/view/detail";
                    if (!view && url.pathname !== "/x/player/wbi/playurl") return null;
                    const q = url.searchParams;
                    return {kind:view ? "view" : "play", aid:q.get("aid") || q.get("avid"),
                        bvid:q.get("bvid"), cid:q.get("cid")};
                } catch { return null; }
            }
            function keep(key, body) {
                if (!key || !body) return;
                if (key.kind === "view") records.view = {code:body.code, video:body.data?.View};
                else records.play = {code:body.code, data:body.data, ...key};
            }
            const send = XMLHttpRequest.prototype.send;
            XMLHttpRequest.prototype.send = function(...args) {
                this.addEventListener("load", function() {
                    if (this.status !== 200) return;
                    const key = match(this.responseURL);
                    if (!key) return;
                    try { keep(key, this.responseType === "json" ? this.response : JSON.parse(this.responseText)); } catch {}
                }, {once:true});
                return send.apply(this, args);
            };
            const fetch = window.fetch;
            window.fetch = function(...args) {
                const result = fetch.apply(this, args);
                result.then(r => {
                    if (!r.ok) return;
                    const key = match(r.url);
                    if (key) return r.clone().json().then(body => keep(key, body));
                }).catch(() => {});
                return result;
            };
        })()
        """#

    // Keep the viewer's profile, tokens outside playback URLs, comments, recommendations
    // and history out of the process pipe. This expression never executes caller input.
    private static let extract = #"""
        (() => {
            const preference = "\#(args[3])";
            const player = window.player;
            if (!player?.getManifest) return null;
            const root = player.getManifest();
            if (!root?.bvid || !root.aid || !root.cid) return "waiting manifest";
            if (root.seasonId || root.episodeId) return "restricted";
            const {view, play} = window.__bdPublicData || {};
            if (!view || !play) return !view ? "waiting view" : "waiting play";
            if (view.code !== 0 || play.code !== 0 || !play.data) return "waiting status";
            const video = view.video, data = play.data;
            if ((play.bvid !== root.bvid && play.aid !== String(root.aid)) || play.cid !== String(root.cid)) return "identity";
            const deny = value => ![undefined, null, false, "false", 0, "0", ""].includes(value);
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
            // The embedded player often only offers 360p and 480p. Ask the public
            // web player for the same part in this anonymous session. Keep the
            // original streams if the query fails or the response is incomplete.
            if (preference !== "basic" && media.dash?.video?.length && media.dash.audio.length) {
                const records = window.__bdPublicData;
                if (!records.web) {
                    const web = records.web = {bvid:root.bvid, cid:root.cid, ready:false};
                    const url = new URL("https://api.bilibili.com/x/player/playurl");
                    url.search = new URLSearchParams({bvid:web.bvid, cid:web.cid, fnval:4048,
                        qn:preference === "best" ? 120 : 80, try_look:1, fourk:1});
                    const abort = new AbortController();
                    const timeout = setTimeout(() => abort.abort(), 6000);
                    fetch(url, {credentials:"include", redirect:"error", signal:abort.signal})
                        .then(r => r.ok ? r.json() : null)
                        .then(j => { if (j?.code === 0) web.data = j.data; })
                        .catch(() => {})
                        .finally(() => { clearTimeout(timeout); web.ready = true; });
                }
                const web = records.web, extra = web.data;
                if (!web.ready) return null;
                if (web.bvid === root.bvid && String(web.cid) === String(root.cid) &&
                    extra && (!extra.bvid || extra.bvid === root.bvid) &&
                    (!extra.cid || String(extra.cid) === String(root.cid)) &&
                    ![extra.is_preview, extra.need_login, extra.needLogin, extra.need_pay,
                      extra.drm_type, extra.is_drm].some(deny) &&
                    Number(data.timelength) > 0 && Math.abs(extra.timelength - data.timelength) <= 1000 &&
                    Array.isArray(extra.dash?.video)) {
                    const size = t => Math.min(t.width, t.height);
                    const base = Math.max(...media.dash.video.map(size));
                    for (const v of extra.dash.video) {
                        if (size(v) > base && !deny(v.drm_type) && !deny(v.is_drm)) media.dash.video.push(track(v));
                    }
                }
            }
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
