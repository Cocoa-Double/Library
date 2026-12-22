using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using NUnit.Framework;

using Cocoa.Lib.Editor.Hotfix;
using Cocoa.Lib.Patch;

namespace Cocoa.Lib.Editor.Tests
{
    /// <summary>
    /// 로컬 폴더를 서버로 쓰는 PatchClient 전체 흐름(확인 → 적용 → 다시 확인)과 킬 스위치·원격 설정·실패 되돌리기를 확인합니다.
    /// </summary>
    /// <remarks>
    /// 폴더 전송과 이 테스트의 handler 는 모두 동기로 끝나는 Task 를 돌려주므로, 비동기 API 를 GetAwaiter().GetResult() 로 바로 기다릴 수 있습니다(UniTask 든 Task 든 같음).
    /// </remarks>
    public sealed class PatchClientTests
    {
        #region Nested Types

        //== Stage 는 통과하고 Commit 에서 실패하는 handler.
        private sealed class FailingHandler : IPatchHandler
        {
            public int Reverted;

            public string Kind
            {
                get { return "custom"; }
            }

            public PatchTiming Timing
            {
                get { return PatchTiming.Runtime; }
            }

            public PatchStatus CheckEntry(PatchEntry entry)
            {
                return PatchStatus.Ok;
            }

            public bool Stage(PatchStageContext context, out string error)
            {
                error = null;
                return true;
            }

            public Task<bool> CommitAsync(PatchStageContext context)
            {
                return Task.FromResult(false);
            }

            public void Revert(PatchStageContext context)
            {
                Reverted++;
            }
        }

        //== 받은 내용을 기록만 하는 Boot handler(코드 핫픽스 자리).
        private sealed class BootHandler : IPatchHandler
        {
            public string Kind
            {
                get { return PatchKind.Code; }
            }

            public PatchTiming Timing
            {
                get { return PatchTiming.Boot; }
            }

            public PatchStatus CheckEntry(PatchEntry entry)
            {
                return PatchStatus.Ok;
            }

            public bool Stage(PatchStageContext context, out string error)
            {
                error = null;
                return true;
            }

            public Task<bool> CommitAsync(PatchStageContext context)
            {
                return Task.FromResult(true);
            }

            public void Revert(PatchStageContext context)
            {
            }
        }

        //== 주소에 marker 가 들어 있으면 요청을 시작하는 순간 예외를 던지는 전송(Allow downloads over HTTP 금지 설정의 SendWebRequest 흉내).
        private sealed class ThrowingTransport : IPatchTransport
        {
            private readonly IPatchTransport _inner;
            private readonly string _marker;

            public ThrowingTransport(IPatchTransport inner, string marker)
            {
                _inner = inner;
                _marker = marker;
            }

            public Task<PatchFetchResult> FetchAsync(string url, long maxBytes, int stallTimeoutSeconds, System.Threading.CancellationToken cancellationToken)
            {
                if (url.Contains(_marker))
                {
                    throw new InvalidOperationException("Insecure connection not allowed");
                }

                return _inner.FetchAsync(url, maxBytes, stallTimeoutSeconds, cancellationToken);
            }
        }

        //== 결과를 직접 줄 때까지 끝나지 않는 전송(같은 캐시 루트의 동시 확인 시험).
        private sealed class PendingTransport : IPatchTransport
        {
            public readonly TaskCompletionSource<PatchFetchResult> Pending = new TaskCompletionSource<PatchFetchResult>();

            public Task<PatchFetchResult> FetchAsync(string url, long maxBytes, int stallTimeoutSeconds, System.Threading.CancellationToken cancellationToken)
            {
                return Pending.Task;
            }
        }

        //== 첫 조회 몇 번은 예외를 던지는 키 목록(부팅 때 원격 설정을 다시 만들다 실패하는 경우).
        private sealed class FlakyKeys : IPatchKeyResolver
        {
            private readonly IPatchKeyResolver _inner;
            public int FailuresLeft;

            public FlakyKeys(IPatchKeyResolver inner, int failures)
            {
                _inner = inner;
                FailuresLeft = failures;
            }

            public bool TryGetVerifier(string keyId, out ISignatureVerifier verifier)
            {
                if (FailuresLeft > 0)
                {
                    FailuresLeft--;
                    throw new InvalidOperationException("아직 읽을 수 없음");
                }

                return _inner.TryGetVerifier(keyId, out verifier);
            }
        }

        #endregion

        #region Fields

        private string _server;
        private string _cache;
        private PatchKeyRing _keys;
        private Func<byte[], string, IList<string>> _savedValidator;

        #endregion

        #region Setup

        [SetUp]
        public void SetUp()
        {
            _server = PatchTestSupport.CreateTempDirectory();
            _cache = PatchTestSupport.CreateTempDirectory();
            _keys = PatchTestSupport.CreateKeyRing();
            PatchFiles.OverrideRootForTests(_cache);

            //== 부팅 재검증(원격 설정·킬 스위치 재구성)이 이 테스트의 키·캐시·시각을 쓰게 합니다.
            PatchTestSupport.UseBootOptions(_keys, _cache);

            //== code 항목 서명은 검사기가 있어야 합니다. 이 테스트의 code 항목은 가짜 바이트라 통과시키는 검사기를 둡니다.
            _savedValidator = PatchSigner.CodeEntryValidator;
            PatchSigner.CodeEntryValidator = (data, buildId) => new List<string>();
            PatchKillSwitch.ResetForTests();
            RemoteConfig.ResetForTests();
        }

        [TearDown]
        public void TearDown()
        {
            PatchFiles.OverrideRootForTests(null);
            PatchBootOptions.ResetForTests();
            PatchSigner.CodeEntryValidator = _savedValidator;
            PatchKillSwitch.ResetForTests();
            RemoteConfig.ResetForTests();
            PatchTestSupport.DeleteDirectory(_server);
            PatchTestSupport.DeleteDirectory(_cache);
        }

        #endregion

        #region Tests

        [Test]
        public void CheckAndApply_ConfigFile_UpdatesRemoteConfig()
        {
            RemoteConfig.SetDefault("banner", "summer");
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter", "gold_rate", "1.5"));

            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            PatchPlan plan = Check(client);
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);
            Assert.IsTrue(plan.HasUpdates);
            Assert.AreEqual("summer", RemoteConfig.GetString("banner"), "Apply 전에는 그대로");

            PatchApplyResult result = Apply(client, plan);
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.ToString());
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"));
            Assert.AreEqual(1.5f, RemoteConfig.GetFloat("gold_rate"));

            //== 같은 매니페스트를 다시 확인하면 받을 것이 없습니다.
            PatchPlan again = Check(client);
            Assert.AreEqual(PatchStatus.Ok, again.Status);
            Assert.IsFalse(again.HasUpdates);
        }

        [Test]
        public void Check_InlineConfigAndKillSwitch_AppliedImmediately()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.config.Add(new PatchConfigItem("event_on", "true"));
            manifest.killSwitch.disableCodeHotfix = true;
            manifest.killSwitch.disabledFeatures.Add("shop");
            Publish(manifest, new List<PatchSigner.PublishFile>());

            PatchPlan plan = Check(CreateClient());
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);
            Assert.IsTrue(RemoteConfig.GetBool("event_on"));
            Assert.IsFalse(PatchKillSwitch.IsCodeHotfixEnabled);
            Assert.IsFalse(PatchKillSwitch.IsFeatureEnabled("shop"));
            Assert.IsTrue(PatchKillSwitch.IsFeatureEnabled("gacha"));
        }

        [Test]
        public void KillSwitch_RemoteCannotEnableLocallyDisabled()
        {
            PatchKillSwitch.SetLocalFeature("debug_menu", false);
            PatchKillSwitch.SetLocalCodeHotfix(false);
            Publish(1);
            Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status);

            //== 원격 매니페스트에 끄기가 없어도 로컬에서 끈 것은 그대로 꺼져 있습니다.
            Assert.IsFalse(PatchKillSwitch.IsFeatureEnabled("debug_menu"));
            Assert.IsFalse(PatchKillSwitch.IsCodeHotfixEnabled);
        }

        [Test]
        public void KillSwitch_PersistsAcrossRestart()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.killSwitch.disableDataPatch = true;
            Publish(manifest, new List<PatchSigner.PublishFile>());
            Check(CreateClient());

            //== 앱을 다시 켠 것처럼 메모리 상태를 버리면 디스크(state.json)에서 다시 읽습니다.
            PatchKillSwitch.ResetForTests();
            Assert.IsFalse(PatchKillSwitch.IsDataPatchEnabled);
        }

        [Test]
        public void Check_OlderSequenceAfterNewer_Rejected()
        {
            Publish(5);
            Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status);

            Publish(4);
            PatchPlan plan = Check(CreateClient());
            Assert.AreEqual(PatchStatus.OldSequence, plan.Status);
        }

        [Test]
        public void Check_ServerDown_KeepsLastVerifiedConfig()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            PatchTestSupport.DeleteDirectory(_server);
            RemoteConfig.ResetForTests();
            PatchPlan plan = Check(CreateClient().AddHandler(new RemoteConfigPatchHandler()));
            Assert.AreEqual(PatchStatus.DownloadFailed, plan.Status);
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"), "서명을 다시 확인한 슬롯에서 마지막 검증 값을 다시 만듦");
        }

        [Test]
        public void CheckWithoutApply_BootStillUsesCurrentSlots()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            //== 새 매니페스트를 확인만 하고 적용하지 못한 채 앱이 꺼진 경우: config 슬롯(sequence 1)의 하한은 그대로라 부팅 때 지난 값을 다시 만듭니다.
            Publish(2, PatchTestSupport.ConfigFile("main", "banner", "spring"));
            Assert.IsTrue(Check(client).HasUpdates);
            RemoteConfig.ResetForTests();
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"));

            //== 적용하면 하한이 2 로 올라가고 새 값이 됩니다.
            Apply(client, Check(client));
            RemoteConfig.ResetForTests();
            Assert.AreEqual("spring", RemoteConfig.GetString("banner"));
            Assert.AreEqual(2L, new PatchStateStore(_cache).GetSlotFloor(PatchKind.Config));
        }

        [Test]
        public void Apply_InterruptedDownload_RejectedAndActiveKept()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            Publish(2, PatchTestSupport.ConfigFile("main", "banner", "spring"));
            string file = Path.Combine(_server, "config", "2", "main");
            byte[] full = File.ReadAllBytes(file);
            byte[] half = new byte[full.Length / 2];
            Array.Copy(full, half, half.Length);
            File.WriteAllBytes(file, half);

            PatchApplyResult result = Apply(client, Check(client));
            Assert.AreEqual(PatchStatus.SizeMismatch, result.Status);
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"));
            Assert.AreEqual(1L, client.Slots.ReadActiveRecord(PatchKind.Config).sequence);
        }

        [Test]
        public void Apply_ReplacedFile_HashMismatch()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            string file = Path.Combine(_server, "config", "1", "main");
            byte[] bytes = File.ReadAllBytes(file);
            bytes[bytes.Length - 2] ^= 0x01;
            File.WriteAllBytes(file, bytes);

            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            PatchApplyResult result = Apply(client, Check(client));
            Assert.AreEqual(PatchStatus.HashMismatch, result.Status);
            Assert.IsNull(RemoteConfig.GetString("banner"));
        }

        [Test]
        public void Apply_HandlerCommitFails_SlotReverted()
        {
            FailingHandler handler = new FailingHandler();
            Publish(1, new PatchSigner.PublishFile { Kind = "custom", Id = "x", Data = PatchTestSupport.Utf8("data") });
            PatchClient client = CreateClient().AddHandler(handler);
            PatchApplyResult result = Apply(client, Check(client));
            Assert.AreEqual(PatchStatus.HandlerFailed, result.Status);
            Assert.AreEqual(1, handler.Reverted);
            Assert.IsNull(client.Slots.ReadActive("custom", "x"), "되돌린 뒤 active 에 남지 않음");
        }

        [Test]
        public void Apply_RemovedConfigEntry_DropsLayer()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"));

            Publish(2);
            PatchPlan plan = Check(client);
            Assert.IsTrue(plan.HasUpdates, "빠진 항목도 갱신");
            Assert.AreEqual(PatchStatus.Ok, Apply(client, plan).Status);
            Assert.IsNull(RemoteConfig.GetString("banner"));
        }

        [Test]
        public void CodeEntry_WithKillSwitch_Disabled_AndBootTimingNeedsRestart()
        {
            PatchSigner.PublishFile code = new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "patch.dll", Data = new byte[] { 1, 2, 3 }, BuildId = "build-a" };
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.killSwitch.disableCodeHotfix = true;
            Publish(manifest, new List<PatchSigner.PublishFile> { code });

            PatchClient client = CreateClient().AddHandler(new BootHandler());
            PatchPlan plan = Check(client);
            Assert.AreEqual(PatchStatus.Disabled, plan.Items[0].Status);

            Publish(2, code);
            plan = Check(client);
            Assert.AreEqual(PatchStatus.Ok, plan.Items[0].Status);
            PatchApplyResult result = Apply(client, plan);
            Assert.AreEqual(PatchStatus.Ok, result.Status, result.ToString());
            Assert.IsTrue(result.RequiresRestart);
        }

        [Test]
        public void CodeEntry_OtherBuild_Skipped()
        {
            Publish(1, new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "patch.dll", Data = new byte[] { 1 }, BuildId = "build-z" });
            PatchPlan plan = Check(CreateClient().AddHandler(new BootHandler()));
            Assert.AreEqual(PatchStatus.BuildIdMismatch, plan.Items[0].Status);
            Assert.IsFalse(plan.HasUpdates);
        }

        [Test]
        public void Entry_WithoutHandler_NoHandler()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "a", "b"));
            PatchPlan plan = Check(CreateClient());
            Assert.AreEqual(PatchStatus.NoHandler, plan.Items[0].Status);
        }

        [Test]
        public void Check_ManifestOverLimit_TooLarge()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClientOptions options = CreateOptions();
            options.MaxManifestBytes = 64;
            PatchPlan plan = Check(new PatchClient(options));
            Assert.AreEqual(PatchStatus.TooLarge, plan.Status, plan.Message);
        }

        [Test]
        public void Check_EntryOverLimit_TooLargeBeforeDownload()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClientOptions options = CreateOptions();
            options.MaxEntryBytes = 8;
            PatchPlan plan = Check(new PatchClient(options).AddHandler(new RemoteConfigPatchHandler()));
            Assert.AreEqual(PatchStatus.TooLarge, plan.Items[0].Status);
            Assert.IsFalse(plan.Items[0].NeedsDownload);
        }

        [Test]
        public void Apply_PlanOlderThanAccepted_Rejected()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            PatchPlan old = Check(client);

            Publish(2, PatchTestSupport.ConfigFile("main", "banner", "spring"));
            Assert.AreEqual(PatchStatus.Ok, Apply(client, Check(client)).Status);

            //== 먼저 받아 둔 옛 계획을 나중에 적용하면 거부합니다(새 값을 옛 값으로 되돌리지 않게).
            PatchApplyResult result = Apply(client, old);
            Assert.AreEqual(PatchStatus.OldSequence, result.Status, result.ToString());
            Assert.AreEqual("spring", RemoteConfig.GetString("banner"));
        }

        [Test]
        public void CodeEntry_KillSwitchOn_ActiveCodeRevoked()
        {
            PatchSigner.PublishFile code = new PatchSigner.PublishFile { Kind = PatchKind.Code, Id = "patch.dll", Data = new byte[] { 1, 2, 3 }, BuildId = "build-a" };
            Publish(1, code);
            PatchClient client = CreateClient().AddHandler(new BootHandler());
            Assert.AreEqual(PatchStatus.Ok, Apply(client, Check(client)).Status);
            Assert.AreEqual(1, client.Slots.ReadActiveRecord(PatchKind.Code).entries.Count);

            //== 코드 핫픽스를 끈 매니페스트: 새로 받지는 않지만 이미 받은 코드는 철회합니다(꺼져 있어도).
            PatchManifest manifest = PatchTestSupport.CreateManifest(2);
            manifest.killSwitch.disableCodeHotfix = true;
            Publish(manifest, new List<PatchSigner.PublishFile> { code });
            PatchPlan plan = Check(client);
            Assert.AreEqual(PatchStatus.Disabled, plan.Items[0].Status);
            Apply(client, plan);
            Assert.AreEqual(0, client.Slots.ReadActiveRecord(PatchKind.Code).entries.Count);
        }

        [Test]
        public void KillSwitch_TamperedState_SignedLatestStillDisables()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.killSwitch.disableDataPatch = true;
            Publish(manifest, new List<PatchSigner.PublishFile>());
            Check(CreateClient());

            //== state.json 의 킬 스위치를 지워도(서명 없는 값) 서명을 다시 확인한 latest 매니페스트의 끄기가 남습니다.
            string state = Path.Combine(_cache, PatchStateStore.FileName);
            File.WriteAllText(state, File.ReadAllText(state).Replace("\"disableDataPatch\":true", "\"disableDataPatch\":false"));
            PatchKillSwitch.ResetForTests();
            Assert.IsFalse(PatchKillSwitch.IsDataPatchEnabled);
        }

        [Test]
        public void RemoteConfig_TamperedBlob_NotLoadedAtBoot()
        {
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.config.Add(new PatchConfigItem("inline", "yes"));
            Publish(manifest, new List<PatchSigner.PublishFile> { PatchTestSupport.ConfigFile("main", "banner", "winter") });
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            string blob = client.Slots.GetActivePath(PatchKind.Config, "main");
            File.WriteAllText(blob, File.ReadAllText(blob).Replace("winter", "hacked"));
            RemoteConfig.ResetForTests();
            Assert.IsNull(RemoteConfig.GetString("banner"), "해시가 맞지 않는 파일 층은 버림");
            Assert.AreEqual("yes", RemoteConfig.GetString("inline"), "서명된 매니페스트의 인라인 값은 남음");
        }

        [Test]
        public void Publish_ReservedId_Refused()
        {
            Assert.Throws<ArgumentException>(() => Publish(1, new PatchSigner.PublishFile { Kind = PatchKind.Config, Id = "slot.json", Data = new byte[1] }));
            Assert.Throws<ArgumentException>(() => Publish(1, new PatchSigner.PublishFile { Kind = PatchKind.Config, Id = "main.tmp", Data = new byte[1] }));
        }

        [Test]
        public void Boot_AppUpdated_OldVersionSlotsAndInlineConfigIgnored()
        {
            //== 1.2.0 용 매니페스트(설정 파일 + 인라인)를 받은 뒤 앱을 1.3.0 으로 업데이트하고 오프라인으로 켠 경우: 옛 버전용 값은 올리지 않습니다.
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.appVersion = "1.2.0";
            manifest.config.Add(new PatchConfigItem("inline", "v1-only"));
            Publish(manifest, new List<PatchSigner.PublishFile> { PatchTestSupport.ConfigFile("main", "banner", "v1-only") });
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Assert.AreEqual(PatchStatus.Ok, Apply(client, Check(client)).Status);

            RemoteConfig.ResetForTests();
            PatchBootOptions.AppVersion = "1.3.0";
            Assert.AreEqual("(default)", RemoteConfig.GetString("banner", "(default)"), "config 슬롯");
            Assert.AreEqual("(default)", RemoteConfig.GetString("inline", "(default)"), "latest 의 인라인 설정");

            //== 같은 버전으로 켜면 그대로 씁니다.
            RemoteConfig.ResetForTests();
            PatchBootOptions.AppVersion = PatchTestSupport.AppVersion;
            Assert.AreEqual("v1-only", RemoteConfig.GetString("banner", "(default)"));
            Assert.AreEqual("v1-only", RemoteConfig.GetString("inline", "(default)"));
        }

        [Test]
        public void Boot_EntryMinAppVersion_ReappliedPerEntry()
        {
            //== 항목 단위 최소 앱 버전도 부팅 때 다시 봅니다(앱을 내린 기기 등에서 그 항목만 빠짐).
            PatchSigner.PublishFile late = PatchTestSupport.ConfigFile("late", "late_key", "on");
            late.MinAppVersion = "1.2.0";
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"), late);
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Assert.AreEqual(PatchStatus.Ok, Apply(client, Check(client)).Status);

            RemoteConfig.ResetForTests();
            PatchBootOptions.AppVersion = "1.1.0";
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"), "제한 없는 항목은 그대로");
            Assert.IsNull(RemoteConfig.GetString("late_key"), "최소 버전에 못 미치는 항목은 올리지 않음");
        }

        [Test]
        public void Check_OtherAppManifest_Rejected()
        {
            //== 같은 키·채널을 쓰는 다른 앱의 매니페스트(appId 가 다름)는 받지 않습니다.
            PatchManifest manifest = PatchTestSupport.CreateManifest(1);
            manifest.appId = "com.other.game";
            manifest.config.Add(new PatchConfigItem("banner", "other"));
            Publish(manifest, new List<PatchSigner.PublishFile>());
            PatchPlan plan = Check(CreateClient());
            Assert.AreEqual(PatchStatus.AppIdMismatch, plan.Status);
            Assert.IsNull(RemoteConfig.GetString("banner"));

            //== 서명 도구는 appId 가 없는 매니페스트를 서명하지 않습니다.
            PatchManifest empty = PatchTestSupport.CreateManifest(2);
            empty.appId = string.Empty;
            Assert.Throws<ArgumentException>(() => Publish(empty, new List<PatchSigner.PublishFile>()));
        }

        [Test]
        public void Transport_ThrowingOnStart_DownloadFailed_StagingCleaned()
        {
            //== 매니페스트 요청이 시작부터 예외면 예외 대신 DownloadFailed.
            PatchClientOptions options = CreateOptions();
            options.Transport = new ThrowingTransport(new FolderPatchTransport(_server), PatchManifest.FileName);
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchPlan failed = new PatchClient(options).CheckAsync().GetAwaiter().GetResult();
            Assert.AreEqual(PatchStatus.DownloadFailed, failed.Status);

            //== 항목 요청이 예외면 그 종류만 DownloadFailed 이고 staging 을 남기지 않습니다.
            options.Transport = new ThrowingTransport(new FolderPatchTransport(_server), "config");
            PatchClient client = new PatchClient(options).AddHandler(new RemoteConfigPatchHandler());
            PatchApplyResult result = Apply(client, Check(client));
            Assert.AreEqual(PatchStatus.DownloadFailed, result.Status, result.ToString());
            Assert.IsFalse(Directory.Exists(client.Slots.GetSlotDirectory(PatchKind.Config, PatchCacheSlots.StagingFolder)), "staging 을 버림");
            Assert.IsNull(RemoteConfig.GetString("banner"));
        }

        [Test]
        public void Apply_TamperedUnchangedBlob_DetectedAndRedownloaded()
        {
            //== 바뀌지 않은 항목(other)의 blob 이 디스크에서 바뀌면, 다른 항목(main)이 바뀌어 그 종류를 다시 올릴 때 해시로 잡고 지워 다음에 다시 받습니다.
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"), PatchTestSupport.ConfigFile("other", "x", "1"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));
            string blob = client.Slots.GetActivePath(PatchKind.Config, "other");
            File.WriteAllText(blob, File.ReadAllText(blob).Replace("\"1\"", "\"9\""));

            Publish(2, PatchTestSupport.ConfigFile("main", "banner", "spring"), PatchTestSupport.ConfigFile("other", "x", "1"));
            PatchApplyResult result = Apply(client, Check(client));
            Assert.AreEqual(PatchStatus.HashMismatch, result.Status, result.ToString());
            Assert.AreEqual("1", RemoteConfig.GetString("x"), "변조된 값이 올라가지 않음");
            Assert.IsFalse(File.Exists(blob), "변조된 blob 은 지움");

            //== 다음 확인에서 다시 받아 올립니다.
            Assert.AreEqual(PatchStatus.Ok, Apply(client, Check(client)).Status);
            Assert.AreEqual("spring", RemoteConfig.GetString("banner"));
            Assert.AreEqual("1", RemoteConfig.GetString("x"));
        }

        [Test]
        public void SameCacheRoot_SecondClientCanceledWhileBusy()
        {
            //== 끝나지 않은 받기를 기다리는 동안 다른 클라이언트를 부릅니다. Unity 의 동기화 문맥이 있으면 이어지는 코드가 다음 프레임으로 미뤄져
            //== 아래에서 결과를 바로 기다릴 수 없으므로, 이 테스트 동안만 문맥을 비워 이어지는 코드가 그 자리에서 돌게 합니다.
            System.Threading.SynchronizationContext savedContext = System.Threading.SynchronizationContext.Current;
            System.Threading.SynchronizationContext.SetSynchronizationContext(null);
            try
            {
                CheckWhileBusy();
            }
            finally
            {
                System.Threading.SynchronizationContext.SetSynchronizationContext(savedContext);
            }
        }

        private void CheckWhileBusy()
        {
            PendingTransport pending = new PendingTransport();
            PatchClientOptions options = CreateOptions();
            options.Transport = pending;
            //== UniTask 가 있으면 UniTask, 없으면 Task 라 awaiter 를 var 로 받습니다(이 테스트 어셈블리에는 COCOALIB_UNITASK 정의가 없음).
            var first = new PatchClient(options).CheckAsync().GetAwaiter();

            //== 같은 캐시 루트를 쓰는 다른 클라이언트는 기다리지 않고 Canceled.
            PatchPlan second = Check(CreateClient());
            Assert.AreEqual(PatchStatus.Canceled, second.Status);

            pending.Pending.SetResult(PatchFetchResult.Fail("끝"));
            Assert.AreEqual(PatchStatus.DownloadFailed, first.GetResult().Status);
            Publish(1);
            Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status, "끝난 뒤에는 다시 확인 가능");
        }

        [Test]
        public void RemoteConfig_DiskRebuildFailure_RetriedOnNextLookup()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            //== 다시 켠 뒤 첫 조회에서 디스크를 읽다 실패하면(메인 스레드 밖 등) 그 조회는 기본값이고, 실패를 저장하지 않아 다음 조회에서 다시 읽습니다.
            RemoteConfig.ResetForTests();
            RemoteConfig.SetDefault("banner", "builtin");
            PatchBootOptions.Keys = new FlakyKeys(_keys, 1);
            Assert.AreEqual("builtin", RemoteConfig.GetString("banner"));
            Assert.AreEqual("winter", RemoteConfig.GetString("banner"));
        }

        [Test]
        public void SlotManifestPack_SingleFile_CorruptRejected()
        {
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            //== 매니페스트와 서명은 한 파일(manifest.pack)이라 짝이 어긋날 수 없습니다. 묶음이 깨지면 슬롯을 올리지 않습니다.
            Assert.IsTrue(client.Slots.TryReadActiveManifest(PatchKind.Config, out byte[] manifest, out byte[] signature));
            Assert.IsTrue(_keys.TryGetVerifier("live-test", out ISignatureVerifier verifier) && verifier.Verify(manifest, signature));
            string pack = Path.Combine(client.Slots.GetSlotDirectory(PatchKind.Config, PatchCacheSlots.ActiveFolder), PatchCacheSlots.ManifestPackFileName);
            byte[] bytes = File.ReadAllBytes(pack);
            Array.Resize(ref bytes, 6);
            File.WriteAllBytes(pack, bytes);
            RemoteConfig.ResetForTests();
            Assert.IsNull(RemoteConfig.GetString("banner"));
            Assert.IsFalse(PatchFiles.TryUnpack(bytes, out _, out _));
        }

        [Test]
        public void ChannelSwitch_SameSequenceOnReturn_Accepted()
        {
            //== live(3) → qa(1) → 다시 live(3, 서버 그대로). 받은 매니페스트 해시를 채널별로 두므로 qa 를 거쳐도 같은 live 매니페스트를 받습니다.
            string qaServer = PatchTestSupport.CreateTempDirectory();
            try
            {
                Publish(3);
                PatchManifest qa = PatchTestSupport.CreateManifest(1);
                qa.channel = "qa";
                List<PatchSigner.PublishFile> none = new List<PatchSigner.PublishFile>();
                PatchSigner.AddEntries(qa, none);
                PatchSigner.PublishToFolder(qaServer, qa, none, PatchTestSupport.LiveKey.PrivateKeyXml);

                Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status, "live");
                PatchClientOptions qaOptions = CreateOptions();
                qaOptions.BaseUrl = qaServer;
                qaOptions.Channel = "qa";
                qaOptions.Transport = new FolderPatchTransport(qaServer);
                Assert.AreEqual(PatchStatus.Ok, Check(new PatchClient(qaOptions)).Status, "qa");
                PatchPlan again = Check(CreateClient());
                Assert.AreEqual(PatchStatus.Ok, again.Status, again.Message);

                //== 채널별 latest 묶음이라 qa 를 받은 뒤에도 live 의 마지막 묶음이 남습니다.
                Assert.IsTrue(File.Exists(Path.Combine(_cache, PatchStateStore.LatestPackPrefix + "live.pack")));
                Assert.IsTrue(File.Exists(Path.Combine(_cache, PatchStateStore.LatestPackPrefix + "qa.pack")));
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(qaServer);
            }
        }

        [Test]
        public void KillSwitchAndInlineConfig_AfterChannelSwitch_BootUsesBootChannel()
        {
            //== live 를 받은 뒤 qa(코드 핫픽스 끔)를 받아도, 부팅 채널이 live 면 킬 스위치·인라인 설정은 live 의 값만 씁니다(state 의 킬 스위치도 채널별).
            string qaServer = PatchTestSupport.CreateTempDirectory();
            try
            {
                PatchManifest live = PatchTestSupport.CreateManifest(3);
                live.config.Add(new PatchConfigItem("k", "live"));
                Publish(live, new List<PatchSigner.PublishFile>());
                PatchManifest qa = PatchTestSupport.CreateManifest(1);
                qa.channel = "qa";
                qa.killSwitch.disableCodeHotfix = true;
                qa.config.Add(new PatchConfigItem("k", "qa"));
                List<PatchSigner.PublishFile> none = new List<PatchSigner.PublishFile>();
                PatchSigner.AddEntries(qa, none);
                PatchSigner.PublishToFolder(qaServer, qa, none, PatchTestSupport.LiveKey.PrivateKeyXml);

                Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status);
                PatchClientOptions qaOptions = CreateOptions();
                qaOptions.BaseUrl = qaServer;
                qaOptions.Channel = "qa";
                qaOptions.Transport = new FolderPatchTransport(qaServer);
                Assert.AreEqual(PatchStatus.Ok, Check(new PatchClient(qaOptions)).Status);

                RemoteConfig.ResetForTests();
                PatchKillSwitch.ResetForTests();
                Assert.AreEqual("live", RemoteConfig.GetString("k"));
                Assert.IsTrue(PatchKillSwitch.IsCodeHotfixEnabled, "qa 의 끄기가 live 부팅에 섞이지 않음");

                //== 부팅 채널을 qa 로 바꾸면 qa 의 끄기가 걸립니다.
                PatchBootOptions.Channel = "qa";
                RemoteConfig.ResetForTests();
                PatchKillSwitch.ResetForTests();
                Assert.AreEqual("qa", RemoteConfig.GetString("k"));
                Assert.IsFalse(PatchKillSwitch.IsCodeHotfixEnabled);
                Assert.IsTrue(new PatchStateStore(_cache).GetKillSwitch("qa").disableCodeHotfix);
                Assert.IsFalse(new PatchStateStore(_cache).GetKillSwitch("live").disableCodeHotfix);
            }
            finally
            {
                PatchTestSupport.DeleteDirectory(qaServer);
            }
        }

        [Test]
        public void LatestPackMissing_SameSequence_Accepted()
        {
            //== 마지막 묶음 파일이 사라져도 해시는 state 에 있어 같은 서버 매니페스트를 다시 받습니다. 같은 번호의 다른 내용은 거부합니다.
            Publish(3);
            Assert.AreEqual(PatchStatus.Ok, Check(CreateClient()).Status);
            File.Delete(Path.Combine(_cache, PatchStateStore.LatestPackPrefix + "live.pack"));
            PatchPlan plan = Check(CreateClient());
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);

            PatchManifest other = PatchTestSupport.CreateManifest(3);
            other.issuedAt = PatchVersion.FormatUtc(PatchTestSupport.Now.AddMinutes(1));
            Publish(other, new List<PatchSigner.PublishFile>());
            Assert.AreEqual(PatchStatus.OldSequence, Check(CreateClient()).Status);
        }

        [Test]
        public void TwoClients_StaleInstanceState_FloorNotRegressed()
        {
            //== 같은 캐시 루트의 두 클라이언트: B 가 들고 있던 옛 state 가 A 가 올린 바닥(slot floor)을 덮어쓰면 안 됩니다(잠금 직후 디스크에서 다시 읽음).
            PatchClient a = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            PatchClient b = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Publish(1);
            Assert.AreEqual(PatchStatus.Ok, Check(b).Status);
            Publish(2, PatchTestSupport.ConfigFile("main", "k", "v2"));
            Assert.AreEqual(PatchStatus.Ok, Apply(a, Check(a)).Status);
            Assert.AreEqual(2, new PatchStateStore(_cache).GetSlotFloor("config"));

            Publish(3, PatchTestSupport.ConfigFile("main", "k", "v2"));
            PatchPlan plan = Check(b);
            Assert.AreEqual(PatchStatus.Ok, plan.Status, plan.Message);
            long floor = new PatchStateStore(_cache).GetSlotFloor("config");
            Assert.IsTrue(floor >= 2, "바닥이 " + floor + " 로 내려감");
        }

        [Test]
        public void Apply_UnchangedBlobUnreadable_NotDeleted()
        {
            //== 바뀌지 않은 blob 을 읽지 못하면(잠김 등) 지우지 않고 DownloadFailed 로만 둡니다. 다음 확인은 그 항목을 다시 받으므로
            //== 읽기 실패가 계속돼도(잠김 유지) 받은 바이트로 적용에 성공합니다.
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"), PatchTestSupport.ConfigFile("other", "x", "1"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));
            string blob = client.Slots.GetActivePath(PatchKind.Config, "other");

            Publish(2, PatchTestSupport.ConfigFile("main", "banner", "spring"), PatchTestSupport.ConfigFile("other", "x", "1"));
            PatchPlan plan = Check(client);
            PatchApplyResult result;
            PatchApplyResult retried = null;
            using (new FileStream(blob, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                //== 잠금이 읽기를 막는 환경(Windows, Mono)에서만 실패 경로를 봅니다. 그 밖에서는 읽기가 성공해 바로 Ok 입니다.
                result = Apply(client, plan);
                if (result.Status != PatchStatus.Ok)
                {
                    PatchPlan again = Check(client);
                    bool redownload = false;
                    foreach (PatchPlanItem item in again.Items)
                    {
                        redownload |= item.Entry.id == "other" && item.NeedsDownload;
                    }

                    Assert.IsTrue(redownload, "읽지 못한 항목은 다시 받음");
                    retried = Apply(client, again);
                }
            }

            Assert.IsTrue(File.Exists(blob), "읽기 실패로 지우지 않음");
            if (result.Status != PatchStatus.Ok)
            {
                Assert.AreEqual(PatchStatus.DownloadFailed, result.Status, result.ToString());
                Assert.AreEqual(PatchStatus.Ok, retried.Status, "잠김이 계속돼도 받은 바이트로 적용: " + retried);
            }

            Assert.AreEqual("spring", RemoteConfig.GetString("banner"));
        }

        [Test]
        public void RemoteConfig_KeysNotReady_NotCachedAsEmpty()
        {
            //== 키링(Resources 의 Trust Store)을 아직 못 읽었으면 빈 층을 저장하지 않고, 키가 준비된 뒤 다음 조회에서 다시 읽습니다.
            //== 메인 스레드가 아닌 곳의 첫 조회(Resources.Load 실패)로 재현합니다.
            Publish(1, PatchTestSupport.ConfigFile("main", "banner", "winter"));
            PatchClient client = CreateClient().AddHandler(new RemoteConfigPatchHandler());
            Apply(client, Check(client));

            RemoteConfig.ResetForTests();
            PatchKillSwitch.ResetForTests();
            RemoteConfig.SetDefault("banner", "builtin");
            PatchBootOptions.Keys = null;
            System.Reflection.FieldInfo loaded = typeof(PatchKeyRing).GetField("_defaultStoreLoaded", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            loaded.SetValue(null, false);
            try
            {
                string value = null;
                bool ready = true;
                System.Threading.Thread worker = new System.Threading.Thread(() =>
                {
                    value = RemoteConfig.GetString("banner");
                    ready = PatchKeyRing.IsDefaultStoreLoaded;
                });
                worker.Start();
                worker.Join();
                if (ready)
                {
                    Assert.Ignore("이 환경은 다른 스레드에서도 Resources.Load 가 성공합니다.");
                }

                Assert.AreEqual("builtin", value, "키가 없으면 기본값");
                PatchBootOptions.Keys = _keys;
                Assert.AreEqual("winter", RemoteConfig.GetString("banner"), "빈 층을 저장하지 않아 다시 읽음");
            }
            finally
            {
                //== 메인 스레드에서 기본 키링을 다시 읽어 둡니다.
                Assert.IsNotNull(PatchKeyRing.Default);
            }
        }

        [Test]
        public void Options_SignatureLimitAboveCacheLimit_Rejected()
        {
            PatchClientOptions options = CreateOptions();
            options.MaxSignatureBytes = PatchFiles.MaxSignatureBytes + 1;
            Assert.Throws<ArgumentException>(() => new PatchClient(options));
            Assert.Throws<ArgumentException>(() => PatchFiles.Pack(new byte[] { 1 }, new byte[PatchFiles.MaxSignatureBytes + 1]));
        }

        #endregion

        #region Private Helpers

        private PatchClient CreateClient()
        {
            return new PatchClient(CreateOptions());
        }

        private PatchClientOptions CreateOptions()
        {
            return new PatchClientOptions
            {
                BaseUrl = _server,
                Channel = "live",
                Transport = new FolderPatchTransport(_server),
                Keys = _keys,
                UtcNow = () => PatchTestSupport.Now,
                AppVersion = PatchTestSupport.AppVersion,
                AppId = PatchTestSupport.AppId,
                LocalBuildId = "build-a",
                CacheRoot = _cache
            };
        }

        private void Publish(long sequence, params PatchSigner.PublishFile[] files)
        {
            Publish(PatchTestSupport.CreateManifest(sequence), new List<PatchSigner.PublishFile>(files));
        }

        private void Publish(PatchManifest manifest, List<PatchSigner.PublishFile> files)
        {
            PatchSigner.AddEntries(manifest, files);
            PatchSigner.PublishToFolder(_server, manifest, files, PatchTestSupport.LiveKey.PrivateKeyXml);
        }

        private static PatchPlan Check(PatchClient client)
        {
            return client.CheckAsync().GetAwaiter().GetResult();
        }

        private static PatchApplyResult Apply(PatchClient client, PatchPlan plan)
        {
            return client.ApplyAsync(plan).GetAwaiter().GetResult();
        }

        #endregion
    }
}
