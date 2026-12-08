using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using IslandX.Contracts;
using IslandX.Core;
using IslandX.Providers;

namespace WeatherProbe;

internal static class UpdateServiceTests
{
    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public List<Uri> RequestedUris { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri is not null) RequestedUris.Add(request.RequestUri);
            return Task.FromResult(responder(request));
        }
    }

    public static bool Run()
    {
        Console.WriteLine("=== UpdateService / Quota 双目录与 100% 满额池离线自检 ===");

        var passed = 0;
        var failed = 0;

        void RunCase(string name, Func<(bool Ok, string Detail)> body)
        {
            try
            {
                var (ok, detail) = body();
                if (ok)
                {
                    passed++;
                    Console.WriteLine($"  ✓ {name}");
                }
                else
                {
                    failed++;
                    Console.WriteLine($"  ✗ {name} —— {detail}");
                }
            }
            catch (Exception ex)
            {
                failed++;
                Console.WriteLine($"  ✗ {name} —— {ex.GetType().Name}: {ex.Message}");
            }
        }

        // 1. SemVer 解析与比较
        RunCase("SemVer: 标准版本、v 前缀、预发布优先级、build 元数据与非法格式拦截", () =>
        {
            if (!UpdateService.IsNewerVersion("1.1.0", "1.0.2")) return (false, "1.1.0 > 1.0.2 failed");
            if (!UpdateService.IsNewerVersion("v2.0.0", "1.9.9")) return (false, "v2.0.0 > 1.9.9 failed");
            if (UpdateService.IsNewerVersion("1.0.2", "1.0.2")) return (false, "same version marked newer");
            if (UpdateService.IsNewerVersion("1.0.1", "1.0.2")) return (false, "older version marked newer");
            if (UpdateService.CompareVersions("v1.1.0+abc", "1.1.0+def") != 0) return (false, "build metadata not ignored");
            if (UpdateService.CompareVersions("1.1.0", "1.1.0-beta.1") <= 0) return (false, "stable must beat prerelease");
            if (UpdateService.CompareVersions("1.1.0-alpha.2", "1.1.0-alpha.10") >= 0) return (false, "numeric prerelease ordering failed");
            if (UpdateService.CompareVersions("1.1.0-1", "1.1.0-alpha") >= 0) return (false, "numeric prerelease must sort before alpha");

            string?[] bad = [null, "", "abc", "1", "1.2.3-", "1.2.3-a..b", "1.2.3-bad/char"];
            foreach (var b in bad)
            {
                if (UpdateService.TryParseSemVer(b, out _))
                    return (false, $"accepted invalid semver '{b}'");
            }

            return (true, "ok");
        });

        // 2. URL 主机白名单校验
        RunCase("URL Allowlist: 仅允许四个受信任 HTTPS 主机，拒绝 HTTP/伪造子域/凭据/非默认端口/非白名单", () =>
        {
            string[] good =
            [
                "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe.br",
                "https://objects.githubusercontent.com/github-production-release-asset-123/Shima.exe",
                "https://release-assets.githubusercontent.com/asset/Shima.exe.br",
                "https://shima.miruku.tech/update.json",
            ];
            foreach (var u in good)
            {
                if (!UpdateService.IsTrustedDownloadUrl(u))
                    return (false, $"rejected valid url: {u}");
            }

            string?[] bad =
            [
                null,
                "",
                "http://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe",
                "https://evil.com/Shima.exe",
                "https://github.com.evil.com/Shima.exe",
                "https://evil-github.com/Shima.exe",
                "https://user:pass@github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe",
                "https://github.com:8443/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe",
                "file:///C:/Windows/System32/cmd.exe",
            ];
            foreach (var u in bad)
            {
                if (UpdateService.IsTrustedDownloadUrl(u))
                    return (false, $"accepted untrusted url: {u}");
            }

            return (true, "ok");
        });

        // 3. update.json 与 GitHub Releases JSON 解析
        RunCase("Manifest & GitHub Releases JSON 解析：过滤非信任 URL、优先 .br、支持 SHA256SUMS 与拒绝草稿/预发布", () =>
        {
            var exeHash = new string('a', 64);
            var brHash = new string('B', 64);
            var manifestJson = $$"""
            {
              "version": "1.1.0",
              "tag": "v1.1.0",
              "publishedAt": "2026-12-06T10:00:00Z",
              "releaseUrl": "https://evil.example/fake",
              "notesZh": "中文更新说明",
              "notesEn": "English release notes",
              "exeSha256": "{{exeHash}}",
              "exeSize": 190000000,
              "brSha256": "{{brHash}}",
              "brSize": 61000000,
              "urls": [
                "https://evil.com/Shima.exe.br",
                "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe",
                "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe.br"
              ]
            }
            """;

            var parsed = UpdateService.ParseManifestJson(manifestJson);
            if (parsed is null) return (false, "ParseManifestJson returned null");
            if (parsed.Version != "1.1.0" || parsed.Tag != "v1.1.0") return (false, $"ver/tag={parsed.Version}/{parsed.Tag}");
            if (parsed.ExeSha256 != exeHash || parsed.BrSha256 != brHash.ToLowerInvariant()) return (false, "hash normalization failed");
            if (!parsed.ReleaseUrl.StartsWith("https://github.com/Miruku-H/Shima/releases/tag/", StringComparison.Ordinal))
                return (false, $"untrusted releaseUrl was not sanitized: {parsed.ReleaseUrl}");
            if (parsed.Urls.Count != 2 || !parsed.Urls[0].EndsWith(".br", StringComparison.OrdinalIgnoreCase))
                return (false, $"urls ordering/filtering failed: {string.Join(", ", parsed.Urls)}");
            if (parsed.GetLocalizedNotes(isZh: true) != "中文更新说明" || parsed.GetLocalizedNotes(isZh: false) != "English release notes")
                return (false, "localized notes failed");

            var ghJson = $$"""
            {
              "tag_name": "v1.2.0",
              "draft": false,
              "prerelease": false,
              "published_at": "2026-12-07T08:00:00Z",
              "html_url": "https://github.com/Miruku-H/Shima/releases/tag/v1.2.0",
              "body": "Release body",
              "assets": [
                {
                  "name": "Shima.exe",
                  "size": 192000000,
                  "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.2.0/Shima.exe"
                },
                {
                  "name": "Shima.exe.br",
                  "size": 60000000,
                  "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.2.0/Shima.exe.br",
                  "digest": "sha256:{{brHash}}"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "size": 160,
                  "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.2.0/SHA256SUMS.txt"
                }
              ]
            }
            """;

            var ghParsed = UpdateService.ParseGithubReleaseJson(ghJson, out var sumsUrl);
            if (ghParsed is null) return (false, "ParseGithubReleaseJson returned null");
            if (ghParsed.Version != "1.2.0" || ghParsed.BrSha256 != brHash.ToLowerInvariant()) return (false, "gh fields wrong");
            if (sumsUrl is null || !sumsUrl.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal)) return (false, "missing SHA256SUMS asset url");

            var (sumExe, sumBr) = UpdateService.ParseSha256Sums($"{exeHash}  Shima.exe\n{brHash}  Shima.exe.br\n");
            if (sumExe != exeHash || sumBr != brHash.ToLowerInvariant())
                return (false, $"ParseSha256Sums failed: exe={sumExe}, br={sumBr}");

            var draftJson = """{"tag_name":"v9.0.0","draft":true,"prerelease":false,"assets":[]}""";
            var preJson = """{"tag_name":"v9.0.0-rc.1","draft":false,"prerelease":true,"assets":[]}""";
            if (UpdateService.ParseGithubReleaseJson(draftJson, out _) is not null
                || UpdateService.ParseGithubReleaseJson(preJson, out _) is not null)
            {
                return (false, "draft or prerelease was not rejected");
            }

            return (true, "ok");
        });

        // 4. Brotli 往返解压 + SHA-256 通过与篡改拦截
        RunCase("Brotli + SHA-256: 正常压缩包校验解压一致，篡改 .br / 解压后哈希不符 / 缺失哈希均拦截", () =>
        {
            var dir = CreateTempDir("shima-upd-br");
            try
            {
                var payload = BuildSyntheticPePayload(seed: 42, size: 128 * 1024);
                var exeSha = ComputeSha256Hex(payload);
                var brBytes = CompressBrotli(payload);
                var brSha = ComputeSha256Hex(brBytes);

                var brPath = Path.Combine(dir, "Shima.exe.br");
                var outExePath = Path.Combine(dir, "Shima.exe");
                File.WriteAllBytes(brPath, brBytes);

                var (ok, errCode, errDetail) = UpdateService.VerifyAndDecompressBrotliToExe(brPath, brSha, exeSha, outExePath);
                if (!ok) return (false, $"valid brotli failed: {errCode} {errDetail}");
                if (!File.ReadAllBytes(outExePath).AsSpan().SequenceEqual(payload))
                    return (false, "decompressed bytes differ from original");

                // 篡改期望的 exe 哈希 -> 必须拒绝
                var wrongExeSha = new string('0', 64);
                var outExe2 = Path.Combine(dir, "Shima-bad-exe.exe");
                var (ok2, err2, _) = UpdateService.VerifyAndDecompressBrotliToExe(brPath, brSha, wrongExeSha, outExe2);
                if (ok2 || err2 != "hash_mismatch") return (false, $"expected hash_mismatch on exe tamper, got ok={ok2} err={err2}");

                // 篡改 .br 字节 -> 必须拒绝
                var tamperedBr = (byte[])brBytes.Clone();
                tamperedBr[^1] ^= 0xFF;
                var tamperedPath = Path.Combine(dir, "tampered.br");
                File.WriteAllBytes(tamperedPath, tamperedBr);
                var (ok3, err3, _) = UpdateService.VerifyAndDecompressBrotliToExe(tamperedPath, brSha, exeSha, Path.Combine(dir, "out3.exe"));
                if (ok3 || err3 != "hash_mismatch") return (false, $"expected hash_mismatch on br tamper, got ok={ok3} err={err3}");

                // 缺失哈希 -> 必须拒绝
                var (ok4, err4, _) = UpdateService.VerifyAndDecompressBrotliToExe(brPath, "", exeSha, Path.Combine(dir, "out4.exe"));
                if (ok4 || err4 != "hash_missing") return (false, $"expected hash_missing, got ok={ok4} err={err4}");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 5. 端到端离线检查 + 回落 + 下载校验 + 重定向防逃逸 + 节流与跳过 + 预览只读
        RunCase("UpdateService 端到端离线流：主清单失败回落 GitHub+SHA256SUMS、流式下载校验、拦截恶意重定向与 6h 节流", () =>
        {
            var dir = CreateTempDir("shima-upd-e2e");
            try
            {
                var targetDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "stage");
                Directory.CreateDirectory(targetDir);
                var targetExe = Path.Combine(targetDir, "Shima.exe");
                File.WriteAllBytes(targetExe, BuildSyntheticPePayload(seed: 1, size: 4096));

                var newPayload = BuildSyntheticPePayload(seed: 99, size: 64 * 1024);
                var newExeSha = ComputeSha256Hex(newPayload);
                var newBrBytes = CompressBrotli(newPayload);
                var newBrSha = ComputeSha256Hex(newBrBytes);

                var ghJson = $$"""
                {
                  "tag_name": "v1.1.0",
                  "draft": false,
                  "prerelease": false,
                  "html_url": "https://github.com/Miruku-H/Shima/releases/tag/v1.1.0",
                  "body": "Update 1.1.0",
                  "assets": [
                    { "name": "Shima.exe.br", "size": {{newBrBytes.Length}}, "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe.br" },
                    { "name": "Shima.exe", "size": {{newPayload.Length}}, "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/Shima.exe" },
                    { "name": "SHA256SUMS.txt", "size": 160, "browser_download_url": "https://github.com/Miruku-H/Shima/releases/download/v1.1.0/SHA256SUMS.txt" }
                  ]
                }
                """;
                var sumsTxt = $"{newExeSha}  Shima.exe\n{newBrSha}  Shima.exe.br\n";

                var lastVerCfg = new AppConfig { AutoCheckUpdates = true, LastLaunchedVersion = "1.0.2" };
                var testPath = Path.Combine(dir, "cfg-fallback.json");
                lastVerCfg.SaveToFile(testPath);
                var reloadedCfg = AppConfig.LoadFromFile(testPath);
                if (reloadedCfg.LastLaunchedVersion != "1.0.2")
                    return (false, $"LastLaunchedVersion roundtrip failed: {reloadedCfg.LastLaunchedVersion}");

                // 测试主源返回 HTML（SPA 回退）且 api.github.com 403 限流时，免限流静态清单回落链路正常命中
                var fallbackManifestJson = $$"""
                {
                  "version": "1.1.1",
                  "tag": "v1.1.1",
                  "publishedAt": "2026-12-06T05:30:00Z",
                  "releaseUrl": "https://github.com/Miruku-H/Shima/releases/tag/v1.1.1",
                  "notesZh": "v1.1.1 免限流清单测试",
                  "notesEn": "v1.1.1 rate-limit-free manifest test",
                  "exeSha256": "{{newExeSha}}",
                  "exeSize": {{newPayload.Length}},
                  "urls": ["https://github.com/Miruku-H/Shima/releases/download/v1.1.1/Shima.exe"]
                }
                """;
                using var fallbackHandler = new StubHttpHandler(req =>
                {
                    var u = req.RequestUri!.AbsoluteUri;
                    if (u == UpdateService.PrimaryManifestUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<!doctype html><html>SPA fallback</html>", Encoding.UTF8, "text/html") };
                    if (u == UpdateService.FallbackReleaseManifestUrl)
                        return new HttpResponseMessage(HttpStatusCode.NotFound);
                    if (u == UpdateService.FallbackRawManifestUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fallbackManifestJson, Encoding.UTF8, "text/plain") };
                    if (u == UpdateService.FallbackGithubReleaseUrl)
                        return new HttpResponseMessage(HttpStatusCode.Forbidden);
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                });
                var fbCfgPath = Path.Combine(dir, "cfg-raw-fallback.json");
                var fbCfg = new AppConfig { PersistencePathOverride = fbCfgPath };
                using var fallbackSvc = new UpdateService(
                    fbCfg,
                    () => { },
                    currentVersionOverride: "1.0.2",
                    clockUtc: () => DateTimeOffset.UtcNow,
                    customHandler: fallbackHandler,
                    targetExeOverride: null,
                    stagingRootOverride: null,
                    launchHelperOverride: null);
                var fbSnap = fallbackSvc.CheckForUpdatesAsync(force: true).GetAwaiter().GetResult();
                fbCfg.Flush();
                if (fbSnap.Status != UpdateStatus.Available || fbSnap.AvailableUpdate?.Version != "1.1.1")
                    return (false, $"expected raw fallback v1.1.1, got status={fbSnap.Status} ver={fbSnap.AvailableUpdate?.Version} err={fbSnap.ErrorDetail}");
                if (!File.Exists(fbCfgPath) || AppConfig.LoadFromFile(fbCfgPath).LastUpdateCheckUtc is null)
                    return (false, "fallbackSvc did not persist LastUpdateCheckUtc to isolated config");

                var mode = "normal";
                using var handler = new StubHttpHandler(req =>
                {
                    var u = req.RequestUri!.AbsoluteUri;
                    if (u == UpdateService.PrimaryManifestUrl
                        || u == UpdateService.FallbackReleaseManifestUrl
                        || u == UpdateService.FallbackRawManifestUrl)
                        return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    if (u == UpdateService.FallbackGithubReleaseUrl)
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ghJson, Encoding.UTF8, "application/json") };
                    if (u.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sumsTxt, Encoding.UTF8, "text/plain") };
                    if (u.EndsWith("Shima.exe.br", StringComparison.Ordinal))
                    {
                        if (mode == "bad-redirect")
                        {
                            var redir = new HttpResponseMessage(HttpStatusCode.Found);
                            redir.Headers.Location = new Uri("https://evil.example/Shima.exe.br");
                            return redir;
                        }
                        if (mode == "tamper")
                        {
                            var bad = (byte[])newBrBytes.Clone();
                            bad[0] ^= 0xAA;
                            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bad) };
                        }
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newBrBytes) };
                    }
                    if (u.EndsWith("Shima.exe", StringComparison.Ordinal))
                    {
                        if (mode == "bad-redirect")
                        {
                            var redir = new HttpResponseMessage(HttpStatusCode.Found);
                            redir.Headers.Location = new Uri("https://evil.example/Shima.exe");
                            return redir;
                        }
                        if (mode == "tamper")
                        {
                            var bad = (byte[])newPayload.Clone();
                            bad[^1] ^= 0x55;
                            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bad) };
                        }
                        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(newPayload) };
                    }
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                });

                var nowUtc = new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
                var e2eCfgPath = Path.Combine(dir, "cfg-e2e.json");
                var cfg = new AppConfig { PersistencePathOverride = e2eCfgPath };
                var shutdownCalled = false;
                string? launchedPath = null;
                string[]? launchedArgs = null;

                using var svc = new UpdateService(
                    config: cfg,
                    requestShutdown: () => shutdownCalled = true,
                    currentVersionOverride: "1.0.2",
                    clockUtc: () => nowUtc,
                    customHandler: handler,
                    targetExeOverride: targetExe,
                    stagingRootOverride: stageDir,
                    launchHelperOverride: (p, a) => { launchedPath = p; launchedArgs = a; return true; },
                    isAutoStartLaunch: true);

                try
                {
                    // 1) 主清单 503 -> 回落 GitHub API + SHA256SUMS
                    var snap = svc.CheckForUpdatesAsync(force: false).GetAwaiter().GetResult();
                    if (snap.Status != UpdateStatus.Available || !snap.HasUpdate || snap.AvailableUpdate?.Version != "1.1.0")
                        return (false, $"fallback check failed: status={snap.Status} ver={snap.AvailableUpdate?.Version}");
                    if (snap.AvailableUpdate.ExeSha256 != newExeSha || snap.AvailableUpdate.BrSha256 != newBrSha)
                        return (false, "SHA256SUMS hashes not merged");

                    // 2) 6 小时节流（force:false 不应发新请求）
                    var reqCountBefore = handler.RequestedUris.Count;
                    nowUtc = nowUtc.AddHours(2);
                    _ = svc.CheckForUpdatesAsync(force: false).GetAwaiter().GetResult();
                    if (handler.RequestedUris.Count != reqCountBefore)
                        return (false, "6h throttle did not suppress second auto check");

                    // 3) 跳过此版本与清除跳过（且只落盘到隔离临时路径）
                    svc.SkipCurrentUpdate();
                    if (svc.CurrentSnapshot.HasUpdate || !svc.CurrentSnapshot.IsSkipped || cfg.SkippedVersion != "1.1.0")
                        return (false, "SkipCurrentUpdate state wrong");
                    if (!File.Exists(e2eCfgPath) || AppConfig.LoadFromFile(e2eCfgPath).SkippedVersion != "1.1.0")
                        return (false, "SkipCurrentUpdate did not persist to isolated config");
                    svc.ClearSkippedVersion();
                    if (!svc.CurrentSnapshot.HasUpdate || svc.CurrentSnapshot.IsSkipped)
                        return (false, "ClearSkippedVersion failed");
                    if (AppConfig.LoadFromFile(e2eCfgPath).SkippedVersion is not null)
                        return (false, "ClearSkippedVersion did not clear isolated config");

                    // 4) 重定向至非白名单域名 -> 拦截且不残留临时文件
                    mode = "bad-redirect";
                    var redirSnap = svc.DownloadAndApplyUpdateAsync().GetAwaiter().GetResult();
                    if (redirSnap.Status != UpdateStatus.Error || redirSnap.ErrorCode != "untrusted_url")
                        return (false, $"expected untrusted_url, got {redirSnap.Status}/{redirSnap.ErrorCode}");
                    if (Directory.Exists(stageDir) && Directory.GetFiles(stageDir).Length != 0)
                        return (false, "leftover temp files after redirect block");

                    // 5) 篡改响应 -> 校验失败并清理临时文件
                    mode = "tamper";
                    var tamperSnap = svc.DownloadAndApplyUpdateAsync().GetAwaiter().GetResult();
                    if (tamperSnap.Status != UpdateStatus.Error || tamperSnap.ErrorCode != "hash_mismatch")
                        return (false, $"expected hash_mismatch, got {tamperSnap.Status}/{tamperSnap.ErrorCode}");
                    if (Directory.GetFiles(stageDir).Length != 0)
                        return (false, "leftover temp files after hash mismatch");

                    // 6) 正常下载 .br -> 校验解压 -> 启动自替换进程并请求退出
                    mode = "normal";
                    var okSnap = svc.DownloadAndApplyUpdateAsync().GetAwaiter().GetResult();
                    if (okSnap.Status != UpdateStatus.Applying || !shutdownCalled || launchedPath is null || launchedArgs is null)
                        return (false, $"apply launch failed: status={okSnap.Status} shutdown={shutdownCalled}");
                    if (!File.Exists(launchedPath) || UpdateService.ComputeFileSha256(launchedPath) != newExeSha)
                        return (false, "staged exe missing or hash mismatch");
                    if (!Array.Exists(launchedArgs, a => a == "--apply-update")
                        || !Array.Exists(launchedArgs, a => a == "--autostart")
                        || !Array.Exists(launchedArgs, a => a == newExeSha))
                    {
                        return (false, $"unexpected helper args: {string.Join(' ', launchedArgs)}");
                    }

                    // 7) 预览更新不可覆盖真实 exe
                    var preview = UpdateService.CreatePreviewUpdateInfo("9.9.9", "1.0.2");
                    if (!preview.IsPreview || preview.CanDirectInstall || preview.Version != "9.9.9")
                        return (false, "preview UpdateInfo invalid");

                    return (true, "ok");
                }
                finally
                {
                    cfg.Flush();
                }
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 6. 备份轮转（最多 3 份）、校验失败自动回滚与 --cleanup-update 目录隔离
        RunCase("ApplyUpdateCore: 最多保留 3 份备份、二次校验失败自动回滚、--cleanup-update 严守 ShimaUpdate 临时目录", () =>
        {
            var dir = CreateTempDir("shima-upd-apply");
            try
            {
                var appDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(stageDir);

                var targetExe = Path.Combine(appDir, "Shima.exe");
                var oldBytes = BuildSyntheticPePayload(seed: 10, size: 8192);
                var newBytes = BuildSyntheticPePayload(seed: 20, size: 12288);
                var newHash = ComputeSha256Hex(newBytes);
                File.WriteAllBytes(targetExe, oldBytes);

                // 预先放置 4 份历史备份
                string[] presetBackups =
                [
                    "Shima.exe.backup-20261201-080000",
                    "Shima.exe.backup-20261202-080000",
                    "Shima.exe.backup-20261203-080000",
                    "Shima.exe.backup-20261204-080000",
                ];
                foreach (var b in presetBackups)
                    File.WriteAllBytes(Path.Combine(appDir, b), oldBytes);

                var stagedExe = Path.Combine(stageDir, "Shima-1.1.0.exe");
                File.WriteAllBytes(stagedExe, newBytes);
                var markerPath = Path.Combine(dir, "state", "update-failure.json");

                // (a) 模拟替换后校验失败 -> 必须回滚到 oldBytes、落盘故障标记并重拉旧版 exe
                var rbRelaunchCount = 0;
                var rbTargetWasOldAtLaunch = false;
                var rbMarkerExistedAtLaunch = false;
                var (rbOk, _, rbErr) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: false,
                    maxBackups: 3,
                    hashTargetOverrideForTest: _ => new string('f', 64),
                    launchCallbackOverride: (exe, args) =>
                    {
                        rbRelaunchCount++;
                        rbMarkerExistedAtLaunch = File.Exists(markerPath);
                        rbTargetWasOldAtLaunch = File.Exists(exe) && File.ReadAllBytes(exe).AsSpan().SequenceEqual(oldBytes);
                        return args.Length == 0;
                    },
                    failureMarkerPathOverride: markerPath);

                if (rbOk || rbErr != "target_hash_mismatch_rolled_back")
                    return (false, $"expected rollback error, got ok={rbOk} err={rbErr}");
                if (!File.ReadAllBytes(targetExe).AsSpan().SequenceEqual(oldBytes))
                    return (false, "target exe was not rolled back to original bytes");
                if (rbRelaunchCount != 1 || !rbTargetWasOldAtLaunch || !rbMarkerExistedAtLaunch)
                    return (false, $"expected 1 relaunch of rolled-back old exe after marker write: count={rbRelaunchCount}, wasOld={rbTargetWasOldAtLaunch}, marker={rbMarkerExistedAtLaunch}");

                // (b) 正常替换 -> 目标成为 newBytes、备份轮转至最多 3 份、保留 --autostart / --cleanup-update / --just-updated，并清理故障标记
                string[]? relaunchArgs = null;
                var (applyOk, _, applyErr) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: true,
                    maxBackups: 3,
                    hashTargetOverrideForTest: null,
                    launchCallbackOverride: (_, a) => { relaunchArgs = a; return true; },
                    fromVersion: "1.0.2",
                    failureMarkerPathOverride: markerPath);

                if (!applyOk) return (false, $"ApplyUpdateCore failed: {applyErr}");
                if (File.Exists(markerPath))
                    return (false, "successful ApplyUpdateCore did not clear stale failure marker");
                if (!File.ReadAllBytes(targetExe).AsSpan().SequenceEqual(newBytes))
                    return (false, "target exe does not match newBytes");

                var remainingBackups = Directory.GetFiles(appDir, "Shima.exe.backup-*");
                if (remainingBackups.Length != 3)
                    return (false, $"expected 3 backups after rotation, got {remainingBackups.Length}");
                if (File.Exists(Path.Combine(appDir, "Shima.exe.backup-20261201-080000")))
                    return (false, "oldest backup was not pruned");
                if (relaunchArgs is null
                    || !Array.Exists(relaunchArgs, a => a == "--cleanup-update")
                    || !Array.Exists(relaunchArgs, a => a == "--autostart")
                    || !UpdateService.TryGetJustUpdatedFromVersion(relaunchArgs, out var parsedFromVer)
                    || parsedFromVer != "1.0.2")
                {
                    return (false, "relaunch args missing --cleanup-update, --autostart, or --just-updated 1.0.2");
                }

                // (c) --cleanup-update 目录隔离
                var outsideFile = Path.Combine(dir, "do-not-delete.txt");
                File.WriteAllText(outsideFile, "keep");
                var traversal = Path.Combine(stageDir, "..", "do-not-delete.txt");
                if (UpdateService.IsPathInsideUpdateTempDir(outsideFile, stageDir)
                    || UpdateService.IsPathInsideUpdateTempDir(traversal, stageDir)
                    || UpdateService.TryCleanupStagedFile(outsideFile, stageDir)
                    || UpdateService.TryCleanupStagedFile(traversal, stageDir)
                    || !File.Exists(outsideFile))
                {
                    return (false, "cleanup failed to reject path outside temp staging dir");
                }

                if (!UpdateService.IsPathInsideUpdateTempDir(stagedExe, stageDir)
                    || !UpdateService.TryCleanupStagedFile(stagedExe, stageDir)
                    || File.Exists(stagedExe))
                {
                    return (false, "cleanup failed to delete valid staged file");
                }

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 7. AppConfig.AutoCheckUpdates 默认 true、持久化与 ResetSection
        RunCase("AppConfig: AutoCheckUpdates 默认 true、SkippedVersion 往返持久化与 General 重置恢复", () =>
        {
            var dir = CreateTempDir("shima-upd-cfg");
            try
            {
                var defCfg = new AppConfig();
                if (!defCfg.AutoCheckUpdates || defCfg.SkippedVersion is not null)
                    return (false, $"bad defaults: AutoCheckUpdates={defCfg.AutoCheckUpdates} Skipped={defCfg.SkippedVersion}");

                var path = Path.Combine(dir, "config.json");
                defCfg.AutoCheckUpdates = false;
                defCfg.SkippedVersion = "  1.1.0  ";
                defCfg.LastUpdateCheckUtc = new DateTimeOffset(2026, 12, 6, 8, 30, 0, TimeSpan.Zero);
                defCfg.SaveToFile(path);

                var loaded = AppConfig.LoadFromFile(path);
                if (loaded.AutoCheckUpdates || loaded.SkippedVersion != "1.1.0" || loaded.LastUpdateCheckUtc is null)
                    return (false, $"roundtrip failed: auto={loaded.AutoCheckUpdates} skip={loaded.SkippedVersion}");

                loaded.ResetSection(SettingsSection.General);
                if (!loaded.AutoCheckUpdates || loaded.SkippedVersion is not null)
                    return (false, $"ResetSection(General) failed: auto={loaded.AutoCheckUpdates} skip={loaded.SkippedVersion}");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 8. AgyQuotaParser 100% 满额池支持 resetTimeMs=null / <=0
        RunCase("AgyQuotaParser: 未消耗 100% 满额池允许 resetTimeMs=null/<=0（IsReset=false, Effective=1.0, Ok），低额缺 resetTimeMs 仍拒绝", () =>
        {
            const long NowMs = 1_795_760_000_000L;
            var json = $$"""
            [
              {
                "id": "acct1::gemini-5h",
                "resetTimeMs": null,
                "lastAt": {{NowMs - 10_000}},
                "remainingFraction": 1.0,
                "checkpoints": []
              },
              {
                "id": "acct1::3p-5h",
                "resetTimeMs": 0,
                "lastAt": {{NowMs - 10_000}},
                "fraction": 1.0
              },
              {
                "id": "acct1::argon-5h",
                "lastAt": {{NowMs - 10_000}},
                "remainingFraction": 0.9995
              },
              {
                "id": "acct1::gemini-weekly",
                "resetTimeMs": null,
                "lastAt": {{NowMs - 10_000}},
                "remainingFraction": 0.72
              }
            ]
            """;

            var snap = AgyQuotaParser.ParseQuotaSamples(json, timelineJson: null, NowMs);
            if (!snap.HasQuotaData || snap.Pools.Count != 3)
                return (false, $"expected 3 full pools, got HasData={snap.HasQuotaData} count={snap.Pools.Count}");

            AgyPoolGroup? gem = null, tp = null, argon = null;
            foreach (var p in snap.Pools)
            {
                if (p.Key == "gemini") gem = p;
                else if (p.Key == "3p") tp = p;
                else if (p.Key == "argon") argon = p;
            }

            if (gem?.Window5h is not { ResetTimeMs: null, IsReset: false, EffectiveFraction: 1.0, Tone: AgyQuotaTone.Ok })
                return (false, $"gemini-5h unexpected: {gem?.Window5h}");
            if (gem.WindowWeekly is not null)
                return (false, "depleted pool (0.72) with null resetTimeMs should have been rejected");
            if (tp?.Window5h is not { ResetTimeMs: null, IsReset: false, EffectiveFraction: 1.0, Tone: AgyQuotaTone.Ok })
                return (false, $"3p-5h unexpected: {tp?.Window5h}");
            if (argon?.Window5h is not { ResetTimeMs: null, IsReset: false, EffectiveFraction: 1.0, Tone: AgyQuotaTone.Ok })
                return (false, $"argon-5h unexpected: {argon?.Window5h}");

            return (true, "ok");
        });

        // 9. AgyQuotaProvider 双目录监听与时间戳择优（shima-quota-sync 优先于 agy-powertools）
        RunCase("AgyQuotaProvider: 双目录优先 shima-quota-sync（同刻优先 / 较新优先 / 空缺回落）且 HasLocalInstallIn 识别 shima-quota-sync", () =>
        {
            var dir = CreateTempDir("shima-agy-dual");
            try
            {
                const long NowMs = 1_795_760_000_000L;
                var fakeProfile = Path.Combine(dir, "profile");
                var syncDir = Path.Combine(fakeProfile, ".gemini", "antigravity", "plugin_data", "shima-quota-sync");
                var legacyDir = Path.Combine(fakeProfile, ".gemini", "antigravity", "plugin_data", "agy-powertools");
                var convDir = Path.Combine(dir, "conversations");
                Directory.CreateDirectory(syncDir);
                Directory.CreateDirectory(legacyDir);
                Directory.CreateDirectory(convDir);

                if (!AgyQuotaProvider.HasLocalInstallIn(fakeProfile))
                    return (false, "HasLocalInstallIn did not recognize shima-quota-sync dir");

                static string MakeSample(long lastAtMs, double gemFrac, long resetMs) =>
                    $$"""[{"id":"acct::gemini-5h","resetTimeMs":{{resetMs}},"lastAt":{{lastAtMs}},"fraction":{{gemFrac.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}]""";

                // (a) 同刻（tie）：优先主目录 shima-quota-sync (0.80 vs 0.40)
                File.WriteAllText(Path.Combine(syncDir, "quota-samples.json"), MakeSample(NowMs - 5_000, 0.80, NowMs + 3_600_000));
                File.WriteAllText(Path.Combine(legacyDir, "quota-samples.json"), MakeSample(NowMs - 5_000, 0.40, NowMs + 3_600_000));

                using var provider = new AgyQuotaProvider([syncDir, legacyDir], convDir, clockMs: () => NowMs, isHostProcessAlive: () => false);
                var snapTie = provider.RefreshNowForTest();
                var tieFrac = snapTie.Pools.Count > 0 ? snapTie.Pools[0].Window5h?.EffectiveFraction : null;
                if (tieFrac is null || Math.Abs(tieFrac.Value - 0.80) > 0.001)
                    return (false, $"tie should prefer shima-quota-sync (0.80), got {tieFrac}");

                // (b) agy-powertools 样本明显更新 -> 选更新源 (0.45)
                File.WriteAllText(Path.Combine(legacyDir, "quota-samples.json"), MakeSample(NowMs - 1_000, 0.45, NowMs + 3_600_000));
                var snapLegacyNewer = provider.RefreshNowForTest();
                var legacyFrac = snapLegacyNewer.Pools.Count > 0 ? snapLegacyNewer.Pools[0].Window5h?.EffectiveFraction : null;
                if (legacyFrac is null || Math.Abs(legacyFrac.Value - 0.45) > 0.001)
                    return (false, $"fresher legacy should win (0.45), got {legacyFrac}");

                // (c) shima-quota-sync 更新回最新 -> 切回主目录 (0.90)
                File.WriteAllText(Path.Combine(syncDir, "quota-samples.json"), MakeSample(NowMs - 500, 0.90, NowMs + 3_600_000));
                var snapSyncNewer = provider.RefreshNowForTest();
                var syncFrac = snapSyncNewer.Pools.Count > 0 ? snapSyncNewer.Pools[0].Window5h?.EffectiveFraction : null;
                if (syncFrac is null || Math.Abs(syncFrac.Value - 0.90) > 0.001)
                    return (false, $"fresher shima-quota-sync should win (0.90), got {syncFrac}");

                // (d) shima-quota-sync 损坏/清空 -> 无缝回落 agy-powertools (0.45)
                File.WriteAllText(Path.Combine(syncDir, "quota-samples.json"), "{ broken json");
                var snapFallback = provider.RefreshNowForTest();
                var fbFrac = snapFallback.Pools.Count > 0 ? snapFallback.Pools[0].Window5h?.EffectiveFraction : null;
                if (fbFrac is null || Math.Abs(fbFrac.Value - 0.45) > 0.001)
                    return (false, $"corrupt primary should fallback to legacy (0.45), got {fbFrac}");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 10. 5h 池从消耗态跨过 prevReset 恢复为未消耗 100%（resetTimeMs=null, IsReset=false）仍触发一次回满提示
        RunCase("AgyQuotaProvider: 5h 池跨过 prevReset 恢复未消耗 100%（resetTimeMs=null）触发回满提示且不重复", () =>
        {
            var dir = CreateTempDir("shima-agy-refill-nullrt");
            try
            {
                const long T0 = 1_795_760_000_000L;
                const long PrevReset = T0 + 60_000L;
                using var provider = new AgyQuotaProvider(dir, dir, clockMs: () => T0, isHostProcessAlive: () => false);

                var depletedJson = $$"""
                [
                  { "id": "acct1::gemini-5h", "resetTimeMs": {{PrevReset}}, "lastAt": {{T0 - 5_000}}, "remainingFraction": 0.42 }
                ]
                """;
                var untouchedFullJson = $$"""
                [
                  { "id": "acct1::gemini-5h", "resetTimeMs": null, "lastAt": {{PrevReset + 2_000}}, "remainingFraction": 1.0 }
                ]
                """;

                // 基线建立（不弹出提示）
                var baseline = AgyQuotaParser.ParseQuotaSamples(depletedJson, null, T0);
                var baseAct = provider.EvaluateTransitionForTest(baseline, T0);
                if (baseAct is not null)
                    return (false, $"baseline should not emit toast, got {baseAct.Id}");

                // 跨过 PrevReset 后，shima-quota-sync 写入未消耗 100%（resetTimeMs=null, IsReset=false）
                var afterReset = AgyQuotaParser.ParseQuotaSamples(untouchedFullJson, null, PrevReset + 3_000);
                var refillAct = provider.EvaluateTransitionForTest(afterReset, PrevReset + 3_000);
                if (refillAct is null || !refillAct.Id.StartsWith("agy-quota:refilled:gemini-5h:", StringComparison.Ordinal))
                    return (false, $"expected refill toast for untouched 100% pool, got {refillAct?.Id ?? "null"}");

                // 同一周期重复刷新不得再次弹出
                var dupAct = provider.EvaluateTransitionForTest(afterReset, PrevReset + 10_000);
                if (dupAct is not null)
                    return (false, $"duplicate refill toast emitted: {dupAct.Id}");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 11. 真实用户 config.json 防写隔离护栏回归
        RunCase("AppConfig: 测试进程强制拦截真实 %APPDATA%\\IslandX\\config.json 写盘，IsReadOnly 与 PersistencePathOverride 正常工作", () =>
        {
            if (!AppConfig.BlockDefaultPathWritesForTests)
                return (false, "WeatherProbe 未开启 AppConfig.BlockDefaultPathWritesForTests 防写护栏");

            var defaultPath = AppConfig.DefaultFilePath;
            var existedBefore = File.Exists(defaultPath);
            var bytesBefore = existedBefore ? File.ReadAllBytes(defaultPath) : null;
            var mtimeBefore = existedBefore ? File.GetLastWriteTimeUtc(defaultPath) : (DateTime?)null;

            // (a) 未隔离的 new AppConfig() 无论同步 Save / 防抖 RequestSave / 显式 SaveToFile(DefaultFilePath) 都必须被拦截
            var bare = new AppConfig { LyricsEnabled = false };
            var blockedSave = false;
            try { bare.Save(); }
            catch (InvalidOperationException) { blockedSave = true; }
            if (!blockedSave) return (false, "bare.Save() 未拦截对真实 config.json 的写入");

            var blockedReq = false;
            try { bare.RequestSave(); }
            catch (InvalidOperationException) { blockedReq = true; }
            if (!blockedReq) return (false, "bare.RequestSave() 未在落盘/起定时器前拦截");

            var blockedDirect = false;
            try { bare.SaveToFile(defaultPath); }
            catch (InvalidOperationException) { blockedDirect = true; }
            if (!blockedDirect) return (false, "bare.SaveToFile(DefaultFilePath) 未拦截");

            // 大小写与相对路径变体也必须识别为同一路径并拦截
            var defaultVariant = Path.Combine(
                Path.GetDirectoryName(defaultPath)!,
                ".",
                Path.GetFileName(defaultPath).ToUpperInvariant());
            var blockedVariant = false;
            try { bare.SaveToFile(defaultVariant); }
            catch (InvalidOperationException) { blockedVariant = true; }
            if (!blockedVariant) return (false, "路径变体未被识别拦截");

            // (a2) UpdateService 误传未隔离的 new AppConfig() 时，CheckForUpdatesAsync 必须在写盘前拦截
            var fakeManifest = $$"""
            {
              "version": "9.9.9",
              "tag": "v9.9.9",
              "publishedAt": "2026-12-06T10:00:00Z",
              "releaseUrl": "https://github.com/Miruku-H/Shima/releases/tag/v9.9.9",
              "exeSha256": "{{new string('a', 64)}}",
              "exeSize": 1024,
              "urls": ["https://github.com/Miruku-H/Shima/releases/download/v9.9.9/Shima.exe"]
            }
            """;
            using var guardHandler = new StubHttpHandler(_ =>
                new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(fakeManifest, Encoding.UTF8, "application/json"),
                });
            using var guardSvc = new UpdateService(
                new AppConfig(),
                () => { },
                currentVersionOverride: "1.0.2",
                clockUtc: () => DateTimeOffset.UtcNow,
                customHandler: guardHandler,
                targetExeOverride: null,
                stagingRootOverride: null,
                launchHelperOverride: null);
            var blockedUpdateCheck = false;
            try { _ = guardSvc.CheckForUpdatesAsync(force: true).GetAwaiter().GetResult(); }
            catch (InvalidOperationException) { blockedUpdateCheck = true; }
            if (!blockedUpdateCheck) return (false, "UpdateService.CheckForUpdatesAsync 未拦截对真实 config.json 的 RequestSave");

            // (b) IsReadOnly = true 安全静默跳过，不抛错、不写盘
            var ro = new AppConfig { IsReadOnly = true, LyricsEnabled = true };
            ro.Save();
            ro.RequestSave();
            ro.Flush();

            // (c) PersistencePathOverride 正常落盘到隔离临时文件
            var dir = CreateTempDir("shima-cfg-iso");
            try
            {
                var isoPath = Path.Combine(dir, "isolated-config.json");
                var iso = new AppConfig
                {
                    PersistencePathOverride = isoPath,
                    LyricsEnabled = true,
                    Language = UiLanguage.Zh,
                };
                iso.RequestSave();
                iso.Flush();

                if (!File.Exists(isoPath)) return (false, "PersistencePathOverride 未写入隔离文件");
                var reloaded = AppConfig.LoadFromFile(isoPath);
                if (!reloaded.LyricsEnabled || reloaded.Language != UiLanguage.Zh)
                    return (false, $"隔离文件回读不符: lyrics={reloaded.LyricsEnabled} lang={reloaded.Language}");
            }
            finally
            {
                TryDeleteDir(dir);
            }

            // (d) 确认真实 config.json 字节与时间戳毫发无损
            var existedAfter = File.Exists(defaultPath);
            if (existedBefore != existedAfter)
                return (false, $"真实 config.json 存在状态改变: {existedBefore} -> {existedAfter}");
            if (existedBefore)
            {
                var bytesAfter = File.ReadAllBytes(defaultPath);
                var mtimeAfter = File.GetLastWriteTimeUtc(defaultPath);
                if (!bytesBefore!.AsSpan().SequenceEqual(bytesAfter) || mtimeBefore != mtimeAfter)
                    return (false, "真实 config.json 内容或修改时间发生变化");
            }

            return (true, "ok");
        });

        // 12. T1: GetCurrentAppVersion / ResolveAppVersion 不硬编码旧版本，InformationalVersion 缺失时从程序集版本推导
        RunCase("UpdateService (T1): InformationalVersion 缺失时从程序集版本推导兜底，并与当前程序集/csproj 一致", () =>
        {
            var asm = typeof(UpdateService).Assembly;
            var asmVer = asm.GetName().Version;
            if (asmVer is null)
                return (false, "typeof(UpdateService).Assembly.GetName().Version 为 null");

            var expectedFromAsm = $"{asmVer.Major}.{asmVer.Minor}.{Math.Max(0, asmVer.Build)}";
            var infoAttrVer = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;

            if (UpdateService.ResolveAppVersion(null, asmVer) != expectedFromAsm)
                return (false, $"missing InformationalVersion fallback mismatch: expected {expectedFromAsm}, got {UpdateService.ResolveAppVersion(null, asmVer)}");
            if (UpdateService.ResolveAppVersion("   ", asmVer) != expectedFromAsm)
                return (false, "whitespace InformationalVersion did not fall back to assembly version");
            if (UpdateService.ResolveAppVersion("not-a-semver", asmVer) != expectedFromAsm)
                return (false, "invalid InformationalVersion did not fall back to assembly version");
            if (UpdateService.ResolveAppVersion("2.4.1-rc.2+deadbeef", new Version(9, 9, 9, 0)) != "2.4.1-rc.2")
                return (false, "valid InformationalVersion should take precedence and strip build metadata");
            if (UpdateService.ResolveAppVersion(null, null) != "0.0.0")
                return (false, "null assemblyVersion fallback should return neutral 0.0.0");

            var current = UpdateService.GetCurrentAppVersion();
            var expectedCurrent = UpdateService.ResolveAppVersion(infoAttrVer, asmVer);
            if (current != expectedCurrent)
                return (false, $"GetCurrentAppVersion mismatch: got {current}, expected {expectedCurrent}");
            if (!UpdateService.TryParseSemVer(current, out var parsedCur)
                || parsedCur.Major != asmVer.Major
                || parsedCur.Minor != asmVer.Minor
                || parsedCur.Patch != Math.Max(0, asmVer.Build))
            {
                return (false, $"GetCurrentAppVersion ({current}) drifted from assembly version ({expectedFromAsm})");
            }

            return (true, "ok");
        });

        // 13. T3-a: relaunch_failed 时仍兜底重拉新版目标 exe，持久化故障原因供下一次启动读取并保持错误码
        RunCase("ApplyUpdateCore (T3): relaunch_failed 时兜底重拉目标新版 exe、记录故障原因并保持错误码", () =>
        {
            var dir = CreateTempDir("shima-upd-t3-relaunch");
            var prevLang = Loc.Current;
            try
            {
                var appDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(stageDir);

                var targetExe = Path.Combine(appDir, "Shima.exe");
                var oldBytes = BuildSyntheticPePayload(seed: 101, size: 4096);
                var newBytes = BuildSyntheticPePayload(seed: 102, size: 6144);
                var newHash = ComputeSha256Hex(newBytes);
                File.WriteAllBytes(targetExe, oldBytes);

                var stagedExe = Path.Combine(stageDir, "Shima-2.0.0.exe");
                File.WriteAllBytes(stagedExe, newBytes);

                var markerPath = Path.Combine(dir, "state", "update-failure.json");
                var invocations = new List<(string Exe, string[] Args, bool MarkerExisted, bool TargetIsNew)>();

                // (a) 首次携带 --cleanup-update/--just-updated 拉起失败，第二次兜底重拉成功
                var (ok, _, err) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: true,
                    maxBackups: 3,
                    hashTargetOverrideForTest: null,
                    launchCallbackOverride: (exe, args) =>
                    {
                        var markerReady = File.Exists(markerPath);
                        var isNew = File.Exists(exe) && File.ReadAllBytes(exe).AsSpan().SequenceEqual(newBytes);
                        invocations.Add((exe, args, markerReady, isNew));
                        return invocations.Count >= 2;
                    },
                    fromVersion: "1.2.3",
                    replaceTargetOverrideForTest: null,
                    failureMarkerPathOverride: markerPath);

                if (ok || err != "relaunch_failed")
                    return (false, $"expected (false, relaunch_failed), got ok={ok} err={err}");
                if (invocations.Count != 2)
                    return (false, $"expected 2 launch attempts (primary + fallback), got {invocations.Count}");
                if (!string.Equals(invocations[1].Exe, Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase)
                    || !invocations[1].TargetIsNew
                    || !invocations[1].MarkerExisted)
                {
                    return (false, $"fallback relaunch did not target updated exe after persisting marker: exe={invocations[1].Exe}, isNew={invocations[1].TargetIsNew}, marker={invocations[1].MarkerExisted}");
                }
                if (!Array.Exists(invocations[1].Args, a => a == "--autostart")
                    || Array.Exists(invocations[1].Args, a => a == "--just-updated"))
                {
                    return (false, $"unexpected fallback args: {string.Join(' ', invocations[1].Args)}");
                }

                // 模拟下一次启动消费故障标记（一次性读取后删除）+ 双语文案 + 仲裁器与 UpdateService 状态同步
                var notice = UpdateService.ConsumeUpdateFailureNotice(markerPath);
                if (notice is null || notice.ErrorCode != "relaunch_failed")
                    return (false, $"expected persisted relaunch_failed notice, got {notice}");
                if (File.Exists(markerPath) || UpdateService.ConsumeUpdateFailureNotice(markerPath) is not null)
                    return (false, "failure marker was not deleted after first consumption");

                Loc.SetLanguage(UiLanguage.En, notify: false);
                var enAct = UpdateService.BuildUpdateFailureActivity(notice);
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var zhAct = UpdateService.BuildUpdateFailureActivity(notice);
                if (string.IsNullOrWhiteSpace(enAct.Title) || string.IsNullOrWhiteSpace(zhAct.Title)
                    || enAct.Title == zhAct.Title || !enAct.WantsMainSlot)
                {
                    return (false, $"localized failure activity invalid: en={enAct.Title}, zh={zhAct.Title}");
                }

                using var sched = new ActivityScheduler();
                var noticeProvider = new UpdateFailureNoticeProvider(notice);
                sched.Register(noticeProvider);
                noticeProvider.Publish();
                if (sched.Peek()?.Id != enAct.Id)
                    return (false, $"scheduler did not surface failure notice: {sched.Peek()?.Id}");

                using var roSvc = new UpdateService(new AppConfig { IsReadOnly = true }, () => { });
                roSvc.ApplyStartupFailureNotice(notice);
                if (roSvc.CurrentSnapshot.Status != UpdateStatus.Error
                    || roSvc.CurrentSnapshot.ErrorCode != "relaunch_failed"
                    || string.IsNullOrWhiteSpace(roSvc.CurrentSnapshot.ErrorDetail))
                {
                    return (false, $"ApplyStartupFailureNotice failed: {roSvc.CurrentSnapshot}");
                }

                // (b) 新版首次与兜底重拉均失败 -> 触发回滚旧版并再尝试拉起恢复后的旧 exe，仍返回 relaunch_failed
                // 恢复 targetExe 为旧版字节，避免复用 (a) 已升级为 newBytes 的磁盘残留状态
                File.WriteAllBytes(targetExe, oldBytes);
                var allFailAttempts = new List<(string[] Args, bool IsNew, bool IsOld)>();
                var (ok2, _, err2) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: false,
                    maxBackups: 3,
                    hashTargetOverrideForTest: null,
                    launchCallbackOverride: (exe, args) =>
                    {
                        var bytes = File.Exists(exe) ? File.ReadAllBytes(exe) : [];
                        allFailAttempts.Add((
                            args,
                            bytes.AsSpan().SequenceEqual(newBytes),
                            bytes.AsSpan().SequenceEqual(oldBytes)));
                        return false;
                    },
                    fromVersion: null,
                    replaceTargetOverrideForTest: null,
                    failureMarkerPathOverride: markerPath);

                if (ok2 || err2 != "relaunch_failed" || allFailAttempts.Count != 3)
                    return (false, $"all-fail fallback rollback mismatch: ok={ok2}, err={err2}, count={allFailAttempts.Count}");
                if (!allFailAttempts[1].IsNew || allFailAttempts[1].Args.Length != 0
                    || !allFailAttempts[2].IsOld || allFailAttempts[2].Args.Length != 0)
                {
                    return (false, $"expected 2nd attempt on new exe and 3rd attempt on rolled-back old exe, got 2ndNew={allFailAttempts[1].IsNew}, 3rdOld={allFailAttempts[2].IsOld}");
                }
                if (!File.ReadAllBytes(targetExe).AsSpan().SequenceEqual(oldBytes))
                    return (false, "target exe remained on non-launchable newBytes after double relaunch failure");
                var noticeAllFail = UpdateService.ConsumeUpdateFailureNotice(markerPath);
                if (noticeAllFail is null || noticeAllFail.ErrorCode != "relaunch_failed"
                    || noticeAllFail.Detail?.Contains("rolled back", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return (false, $"expected rolled-back detail in failure notice, got {noticeAllFail}");
                }

                return (true, "ok");
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
                TryDeleteDir(dir);
            }
        });

        // 14. T3-b: replace_failed_rolled_back 时回滚旧版、重拉旧 exe、记录故障原因并保持错误码
        RunCase("ApplyUpdateCore (T3): replace_failed_rolled_back 时回滚旧版并重拉旧 exe，记录故障原因且 --just-updated 清理残留标记", () =>
        {
            var dir = CreateTempDir("shima-upd-t3-rollback");
            try
            {
                var appDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(stageDir);

                var targetExe = Path.Combine(appDir, "Shima.exe");
                var oldBytes = BuildSyntheticPePayload(seed: 201, size: 4096);
                var newBytes = BuildSyntheticPePayload(seed: 202, size: 8192);
                var newHash = ComputeSha256Hex(newBytes);
                File.WriteAllBytes(targetExe, oldBytes);

                var stagedExe = Path.Combine(stageDir, "Shima-2.0.1.exe");
                File.WriteAllBytes(stagedExe, newBytes);

                var markerPath = Path.Combine(dir, "state", "update-failure.json");
                var launchAttempts = 0;
                string? relaunchedExe = null;
                string[]? relaunchedArgs = null;
                byte[]? bytesAtRelaunch = null;
                var markerExistedAtRelaunch = false;

                var (ok, backupPath, err) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: true,
                    maxBackups: 3,
                    hashTargetOverrideForTest: null,
                    launchCallbackOverride: (exe, args) =>
                    {
                        launchAttempts++;
                        relaunchedExe = exe;
                        relaunchedArgs = args;
                        markerExistedAtRelaunch = File.Exists(markerPath);
                        bytesAtRelaunch = File.Exists(exe) ? File.ReadAllBytes(exe) : null;
                        return true;
                    },
                    fromVersion: "1.2.3",
                    replaceTargetOverrideForTest: (_, target) =>
                    {
                        // 先破坏目标再抛错，验证回滚一定在重拉之前完成
                        File.WriteAllBytes(target, [0x4D, 0x5A, 0x00, 0x00]);
                        throw new IOException("injected replace failure");
                    },
                    failureMarkerPathOverride: markerPath);

                if (ok || err != "replace_failed_rolled_back:IOException")
                    return (false, $"expected replace_failed_rolled_back:IOException, got ok={ok} err={err}");
                if (backupPath is null || !File.Exists(backupPath))
                    return (false, "backup file missing after rollback");
                if (launchAttempts != 1 || !string.Equals(relaunchedExe, Path.GetFullPath(targetExe), StringComparison.OrdinalIgnoreCase))
                    return (false, $"expected 1 rollback relaunch of {targetExe}, got count={launchAttempts}, exe={relaunchedExe}");
                if (bytesAtRelaunch is null || !bytesAtRelaunch.AsSpan().SequenceEqual(oldBytes))
                    return (false, "target exe was not rolled back to oldBytes before relaunch");
                if (!markerExistedAtRelaunch)
                    return (false, "failure marker was not written before rollback relaunch");
                if (relaunchedArgs is null || !Array.Exists(relaunchedArgs, a => a == "--autostart") || Array.Exists(relaunchedArgs, a => a == "--just-updated"))
                    return (false, $"unexpected rollback relaunch args: {string.Join(' ', relaunchedArgs ?? [])}");

                var notice = UpdateService.ConsumeUpdateFailureNotice(markerPath);
                if (notice is null || notice.ErrorCode != "replace_failed_rolled_back:IOException" || notice.Detail?.Contains("IOException", StringComparison.Ordinal) != true)
                    return (false, $"persisted rollback failure notice wrong: {notice}");

                // 验证 ClearUpdateFailureNotice（供 --just-updated 启动清理）与损坏标记容错消费
                UpdateService.RecordUpdateFailure("relaunch_failed", "stale", markerPath);
                UpdateService.ClearUpdateFailureNotice(markerPath);
                if (File.Exists(markerPath))
                    return (false, "ClearUpdateFailureNotice did not remove marker");

                Directory.CreateDirectory(Path.GetDirectoryName(markerPath)!);
                File.WriteAllText(markerPath, "{ broken json");
                if (UpdateService.ConsumeUpdateFailureNotice(markerPath) is not null || File.Exists(markerPath))
                    return (false, "corrupted failure marker should return null and be deleted");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 15. T4: 过期更新暂存清扫（>7 天删文件、保留 <7 天与边界文件、保留当前进程文件、目录不动、暂存外文件绝不删）
        RunCase("SweepStaleStagingFiles (T4): 清扫 >7 天过期暂存文件，保留近期/当前进程文件，不删目录且绝不越界", () =>
        {
            var dir = CreateTempDir("shima-upd-t4-sweep");
            try
            {
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                var siblingDir = Path.Combine(dir, "ShimaUpdateOther");
                var nestedDir = Path.Combine(stageDir, "nested-dir");
                Directory.CreateDirectory(stageDir);
                Directory.CreateDirectory(siblingDir);
                Directory.CreateDirectory(nestedDir);

                var nowUtc = new DateTime(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

                var oldExe = Path.Combine(stageDir, "Shima-1.0.0.exe");
                var oldBr = Path.Combine(stageDir, "Shima-1.0.1.exe.br");
                var ownOldExe = Path.Combine(stageDir, "Shima-current-proc.exe");
                var exactBoundary = Path.Combine(stageDir, "Shima-exact-7d.exe");
                var recentFile = Path.Combine(stageDir, "Shima-recent.exe");
                var nestedOldFile = Path.Combine(nestedDir, "inside-old.exe");
                var outsideParent = Path.Combine(dir, "outside-old.exe");
                var outsideSibling = Path.Combine(siblingDir, "sibling-old.exe");

                File.WriteAllText(oldExe, "old1");
                File.WriteAllText(oldBr, "old2");
                File.WriteAllText(ownOldExe, "self");
                File.WriteAllText(exactBoundary, "boundary");
                File.WriteAllText(recentFile, "recent");
                File.WriteAllText(nestedOldFile, "nested");
                File.WriteAllText(outsideParent, "outside1");
                File.WriteAllText(outsideSibling, "outside2");

                File.SetLastWriteTimeUtc(oldExe, nowUtc.AddDays(-8));
                File.SetLastWriteTimeUtc(oldBr, nowUtc.AddDays(-7).AddSeconds(-1));
                File.SetLastWriteTimeUtc(ownOldExe, nowUtc.AddDays(-15));
                File.SetLastWriteTimeUtc(exactBoundary, nowUtc.AddDays(-7));
                File.SetLastWriteTimeUtc(recentFile, nowUtc.AddDays(-2));
                File.SetLastWriteTimeUtc(nestedOldFile, nowUtc.AddDays(-20));
                File.SetLastWriteTimeUtc(outsideParent, nowUtc.AddDays(-20));
                File.SetLastWriteTimeUtc(outsideSibling, nowUtc.AddDays(-20));
                Directory.SetLastWriteTimeUtc(nestedDir, nowUtc.AddDays(-20));

                if (UpdateService.IsPathInsideUpdateTempDir(stageDir, stageDir)
                    || UpdateService.IsPathInsideUpdateTempDir(nestedDir, stageDir)
                    || UpdateService.IsPathInsideUpdateTempDir(outsideParent, stageDir)
                    || UpdateService.IsPathInsideUpdateTempDir(outsideSibling, stageDir)
                    || UpdateService.IsPathInsideUpdateTempDir(Path.Combine(stageDir, "..", "outside-old.exe"), stageDir))
                {
                    return (false, "IsPathInsideUpdateTempDir failed directory/traversal/sibling prefix safety check");
                }

                var deleted = UpdateService.SweepStaleStagingFiles(
                    stagingRootOverride: stageDir,
                    maxAgeOverride: TimeSpan.FromDays(7),
                    utcNowOverride: nowUtc,
                    currentProcessPathOverride: ownOldExe);

                if (deleted != 2)
                    return (false, $"expected 2 stale files deleted, got {deleted}");
                if (File.Exists(oldExe) || File.Exists(oldBr))
                    return (false, "stale files >7d were not deleted");
                if (!File.Exists(ownOldExe))
                    return (false, "current process file inside staging dir must not be deleted");
                if (!File.Exists(exactBoundary) || !File.Exists(recentFile))
                    return (false, "recent or exact-7d boundary files were unexpectedly deleted");
                if (!Directory.Exists(nestedDir) || !File.Exists(nestedOldFile))
                    return (false, "directory or file inside subdirectory was touched");
                if (!File.Exists(outsideParent) || !File.Exists(outsideSibling))
                    return (false, "file outside staging directory was deleted");

                var missingDeleted = UpdateService.SweepStaleStagingFiles(
                    stagingRootOverride: Path.Combine(dir, "does-not-exist"),
                    utcNowOverride: nowUtc);
                if (missingDeleted != 0)
                    return (false, $"missing staging dir should delete 0, got {missingDeleted}");

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 16. F05-a: 新版首次与兜底重拉均失败时回滚至旧版并拉起旧 exe（且未提前删除历史备份）
        RunCase("ApplyUpdateCore (F05): 新版双次拉起失败后自动回滚旧版并拉起旧 exe（保持 relaunch_failed 与备份不早删）", () =>
        {
            var dir = CreateTempDir("shima-upd-f05-double-relaunch");
            try
            {
                var appDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(stageDir);

                var targetExe = Path.Combine(appDir, "Shima.exe");
                var oldBytes = BuildSyntheticPePayload(seed: 301, size: 4096);
                var newBytes = BuildSyntheticPePayload(seed: 302, size: 6144);
                var newHash = ComputeSha256Hex(newBytes);
                File.WriteAllBytes(targetExe, oldBytes);

                // 预置旧备份以验证 maxBackups=1 时失败路径不会在重拉前过早删掉既有备份
                var priorBackup = Path.Combine(appDir, "Shima.exe.backup-20261201-080000");
                File.WriteAllBytes(priorBackup, oldBytes);

                var stagedExe = Path.Combine(stageDir, "Shima-2.1.0.exe");
                File.WriteAllBytes(stagedExe, newBytes);
                var markerPath = Path.Combine(dir, "state", "update-failure.json");

                var attempts = new List<(string Exe, string[] Args, bool IsNew, bool IsOld, string? MarkerDetail)>();
                var (ok, backupPath, err) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: true,
                    maxBackups: 1,
                    hashTargetOverrideForTest: null,
                    launchCallbackOverride: (exe, args) =>
                    {
                        var bytes = File.Exists(exe) ? File.ReadAllBytes(exe) : [];
                        string? detail = null;
                        if (File.Exists(markerPath))
                            detail = File.ReadAllText(markerPath, Encoding.UTF8);

                        attempts.Add((
                            exe,
                            args,
                            bytes.AsSpan().SequenceEqual(newBytes),
                            bytes.AsSpan().SequenceEqual(oldBytes),
                            detail));

                        // 前两次（新版首次 + 新版兜底）均失败，第 3 次（回滚后旧版重拉）成功
                        return attempts.Count == 3;
                    },
                    fromVersion: "1.2.3",
                    replaceTargetOverrideForTest: null,
                    failureMarkerPathOverride: markerPath);

                if (ok || err != "relaunch_failed")
                    return (false, $"expected (false, relaunch_failed), got ok={ok} err={err}");
                if (backupPath is null || !File.Exists(backupPath) || !File.Exists(priorBackup))
                    return (false, "backups should not be pruned when relaunch fails and rolls back");
                if (attempts.Count != 3)
                    return (false, $"expected 3 launch attempts (primary new, fallback new, rollback old), got {attempts.Count}");

                if (!attempts[0].IsNew || !Array.Exists(attempts[0].Args, a => a == "--just-updated"))
                    return (false, "1st attempt must target new exe with --just-updated");
                if (!attempts[1].IsNew || attempts[1].Args.Length != 1 || attempts[1].Args[0] != "--autostart")
                    return (false, $"2nd attempt should target new exe with --autostart only: {string.Join(' ', attempts[1].Args)}");
                if (!attempts[2].IsOld || attempts[2].Args.Length != 1 || attempts[2].Args[0] != "--autostart")
                    return (false, $"3rd attempt must target rolled-back old exe with --autostart: isOld={attempts[2].IsOld}");
                if (attempts[2].MarkerDetail?.Contains("rolled back", StringComparison.OrdinalIgnoreCase) != true)
                    return (false, $"failure marker was not updated with rollback detail before 3rd launch: {attempts[2].MarkerDetail}");
                if (!File.ReadAllBytes(targetExe).AsSpan().SequenceEqual(oldBytes))
                    return (false, "target exe on disk was not restored to oldBytes");

                var notice = UpdateService.ConsumeUpdateFailureNotice(markerPath);
                if (notice is null || notice.ErrorCode != "relaunch_failed"
                    || notice.Detail?.Contains("rolled back", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return (false, $"consumed failure notice mismatch: {notice}");
                }

                return (true, "ok");
            }
            finally
            {
                TryDeleteDir(dir);
            }
        });

        // 17. F05-b: target_hash_mismatch_rolled_back 回滚后重拉旧 exe、记录故障通知并正确映射到回滚 UI 提示
        RunCase("ApplyUpdateCore (F05): target_hash_mismatch_rolled_back 回滚旧版后重拉旧 exe 并记录故障提示", () =>
        {
            var dir = CreateTempDir("shima-upd-f05-hash-relaunch");
            var prevLang = Loc.Current;
            try
            {
                var appDir = Path.Combine(dir, "app");
                var stageDir = Path.Combine(dir, "ShimaUpdate");
                Directory.CreateDirectory(appDir);
                Directory.CreateDirectory(stageDir);

                var targetExe = Path.Combine(appDir, "Shima.exe");
                var oldBytes = BuildSyntheticPePayload(seed: 401, size: 4096);
                var newBytes = BuildSyntheticPePayload(seed: 402, size: 6144);
                var newHash = ComputeSha256Hex(newBytes);
                File.WriteAllBytes(targetExe, oldBytes);

                var stagedExe = Path.Combine(stageDir, "Shima-2.2.0.exe");
                File.WriteAllBytes(stagedExe, newBytes);
                var markerPath = Path.Combine(dir, "state", "update-failure.json");

                var launches = new List<(string Exe, string[] Args, bool IsOld, bool MarkerReady)>();
                var (ok, backupPath, err) = UpdateService.ApplyUpdateCore(
                    stagedExePath: stagedExe,
                    targetExePath: targetExe,
                    expectedSha256: newHash,
                    oldPid: null,
                    preserveAutoStart: true,
                    maxBackups: 3,
                    hashTargetOverrideForTest: _ => new string('e', 64),
                    launchCallbackOverride: (exe, args) =>
                    {
                        var isOld = File.Exists(exe) && File.ReadAllBytes(exe).AsSpan().SequenceEqual(oldBytes);
                        launches.Add((exe, args, isOld, File.Exists(markerPath)));
                        return true;
                    },
                    fromVersion: "1.2.3",
                    replaceTargetOverrideForTest: null,
                    failureMarkerPathOverride: markerPath);

                if (ok || err != "target_hash_mismatch_rolled_back" || backupPath is null)
                    return (false, $"expected (false, target_hash_mismatch_rolled_back), got ok={ok} err={err}");
                if (launches.Count != 1 || !launches[0].IsOld || !launches[0].MarkerReady)
                    return (false, $"expected 1 relaunch of old exe with marker ready: count={launches.Count}");
                if (launches[0].Args.Length != 1 || launches[0].Args[0] != "--autostart")
                    return (false, $"unexpected rollback relaunch args: {string.Join(' ', launches[0].Args)}");
                if (!File.ReadAllBytes(targetExe).AsSpan().SequenceEqual(oldBytes))
                    return (false, "target exe was not rolled back to oldBytes");

                var notice = UpdateService.ConsumeUpdateFailureNotice(markerPath);
                if (notice is null || notice.ErrorCode != "target_hash_mismatch_rolled_back"
                    || notice.Detail?.Contains("rolled back", StringComparison.OrdinalIgnoreCase) != true)
                {
                    return (false, $"unexpected failure notice: {notice}");
                }

                Loc.SetLanguage(UiLanguage.En, notify: false);
                var expectedEnTitle = Loc.App.UpdateRolledBackTitle;
                var enAct = UpdateService.BuildUpdateFailureActivity(notice);
                Loc.SetLanguage(UiLanguage.Zh, notify: false);
                var expectedZhTitle = Loc.App.UpdateRolledBackTitle;
                var zhAct = UpdateService.BuildUpdateFailureActivity(notice);
                if (enAct.Title != expectedEnTitle || zhAct.Title != expectedZhTitle || enAct.Title == zhAct.Title)
                    return (false, $"expected UpdateRolledBackTitle for hash-mismatch rollback: en={enAct.Title}, zh={zhAct.Title}");

                using var roSvc = new UpdateService(new AppConfig { IsReadOnly = true }, () => { });
                roSvc.ApplyStartupFailureNotice(notice);
                if (roSvc.CurrentSnapshot.Status != UpdateStatus.Error
                    || roSvc.CurrentSnapshot.ErrorCode != "target_hash_mismatch_rolled_back"
                    || string.IsNullOrWhiteSpace(roSvc.CurrentSnapshot.ErrorDetail))
                {
                    return (false, $"ApplyStartupFailureNotice mismatch: {roSvc.CurrentSnapshot}");
                }

                return (true, "ok");
            }
            finally
            {
                Loc.SetLanguage(prevLang, notify: false);
                TryDeleteDir(dir);
            }
        });

        Console.WriteLine($"UpdateServiceTests 汇总：{passed} 通过，{failed} 失败");
        return failed == 0;
    }

    private static byte[] BuildSyntheticPePayload(int seed, int size)
    {
        var bytes = new byte[size];
        var rng = new Random(seed);
        rng.NextBytes(bytes);
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        return bytes;
    }

    private static byte[] CompressBrotli(byte[] raw)
    {
        using var ms = new MemoryStream();
        using (var br = new BrotliStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        {
            br.Write(raw, 0, raw.Length);
        }
        return ms.ToArray();
    }

    private static string ComputeSha256Hex(byte[] bytes)
        => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch
        {
        }
    }
}
