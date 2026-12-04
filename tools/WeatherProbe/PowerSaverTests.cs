using IslandX.Core;
using IslandX.Interop;
using IslandX.Providers;

namespace WeatherProbe;

public static class PowerSaverTests
{
    public static bool Run()
    {
        Console.WriteLine("=== Windows 节能模式 / 节电模式状态机自检（PowerSaverService + PowerProvider）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        // ---- 1. Win11 24H2+ WNF 路径：AC 与 DC 均可切换，幂等且保留阈值 ----
        {
            var backend = new FakePowerSaverBackend
            {
                SupportsWnf = true,
                HasBattery = true,
                IsOnAc = true,
                BatteryPercent = 96,
                DcThreshold = 10,
                WnfOn = false,
            };

            using var svc = new PowerSaverService(backend, delayWait: _ => true);
            var events = new List<PowerSaverState>();
            svc.StateChanged += s => events.Add(s);
            svc.Start();

            var initOk = !svc.IsActive
                && svc.CanToggle
                && svc.IsOnAcPower
                && svc.CurrentState.SupportsAcToggle
                && svc.CurrentState.DcThresholdPercent == 10;

            var toggleOnOk = svc.ToggleEnergySaver(out var err1)
                && err1 is null
                && svc.IsActive
                && backend.WnfOn
                && backend.DcThreshold == 10 // WNF 路径不破坏用户 DC 阈值
                && backend.WnfSetCalls == 1
                && events.Count == 1
                && events[0].IsActive;

            // 幂等再开一次：不重复写入 WNF
            var idempOnOk = svc.TrySetEnergySaver(true, out var err2)
                && err2 is null
                && backend.WnfSetCalls == 1;

            var toggleOffOk = svc.ToggleEnergySaver(out var err3)
                && err3 is null
                && !svc.IsActive
                && !backend.WnfOn
                && backend.WnfSetCalls == 2
                && events.Count == 2
                && !events[1].IsActive;

            // 外部系统（Quick Settings 等）修改时通过订阅无轮询即时感知
            backend.WnfOn = true;
            backend.FireChanged();
            var extOk = svc.IsActive && events.Count == 3 && events[2].IsActive;

            Check("Win11 24H2+ WNF 路径支持 AC/DC 切换、幂等及外部事件同步",
                initOk && toggleOnOk && idempOnOk && toggleOffOk && extOk,
                $"init={initOk}, on={toggleOnOk}, idemp={idempOnOk}, off={toggleOffOk}, ext={extOk}");
        }

        // ---- 2. 旧版 Windows / 无 WNF 回退：AC 受限不假装成功，DC 切换保留原有阈值 ----
        {
            var backend = new FakePowerSaverBackend
            {
                SupportsWnf = false,
                HasBattery = true,
                IsOnAc = true,
                BatteryPercent = 80,
                DcThreshold = 30,
                CanWriteDc = true,
            };

            using var svc = new PowerSaverService(backend, delayWait: _ => true);
            svc.Start();

            var acBlockedOk = !svc.CanToggle
                && svc.IsOnAcPower
                && !svc.IsActive
                && !svc.TrySetEnergySaver(true, out var acReason)
                && !string.IsNullOrWhiteSpace(acReason)
                && !svc.IsActive
                && backend.DcWriteCalls == 0;

            // 拔掉电源进入 DC 模式
            backend.IsOnAc = false;
            backend.FireChanged();

            var dcReadyOk = svc.CanToggle && !svc.IsOnAcPower && !svc.IsActive;

            // 开启 DC 节电：记住 30%，写入 100%，由系统旗标回读确认
            var dcOnOk = svc.ToggleEnergySaver(out var errOn)
                && errOn is null
                && svc.IsActive
                && backend.DcThreshold == 100
                && backend.DcWriteCalls == 1;

            // 幂等再开一次：不得把 _savedDcThreshold 覆盖成 100
            var dcIdempOk = svc.TrySetEnergySaver(true, out _)
                && backend.DcWriteCalls == 1;

            // 关闭 DC 节电：必须恢复为 30%，绝不能被清零成 0%
            var dcOffOk = svc.ToggleEnergySaver(out var errOff)
                && errOff is null
                && !svc.IsActive
                && backend.DcThreshold == 30
                && backend.DcWriteCalls == 2;

            Check("旧版 Windows 回退：AC 受限不伪造成功，DC 开关完整保留并恢复 30% 原阈值",
                acBlockedOk && dcReadyOk && dcOnOk && dcIdempOk && dcOffOk,
                $"acBlocked={acBlockedOk}, dcReady={dcReadyOk}, dcOn={dcOnOk}, dcIdemp={dcIdempOk}, dcOff={dcOffOk}, thresh={backend.DcThreshold}");
        }

        // ---- 3. 边界：启动时已为 DC=100% 时关闭恢复默认 20%（不抹成 0%）；原为 0% 时仍恢复 0% ----
        {
            var bStartOn = new FakePowerSaverBackend
            {
                SupportsWnf = false,
                HasBattery = true,
                IsOnAc = false,
                BatteryPercent = 70,
                DcThreshold = 100,
                LegacyFlag = true,
                CanWriteDc = true,
            };

            using var svc1 = new PowerSaverService(bStartOn, delayWait: _ => true);
            svc1.Start();
            var offFrom100Ok = svc1.TrySetEnergySaver(false, out _)
                && !svc1.IsActive
                && bStartOn.DcThreshold == PowerSaverService.DefaultRestoreThreshold;

            var bZero = new FakePowerSaverBackend
            {
                SupportsWnf = false,
                HasBattery = true,
                IsOnAc = false,
                BatteryPercent = 70,
                DcThreshold = 0,
                LegacyFlag = false,
                CanWriteDc = true,
            };

            using var svc2 = new PowerSaverService(bZero, delayWait: _ => true);
            svc2.Start();
            var onFromZero = svc2.TrySetEnergySaver(true, out _) && svc2.IsActive && bZero.DcThreshold == 100;
            var offToZero = svc2.TrySetEnergySaver(false, out _) && !svc2.IsActive && bZero.DcThreshold == 0;

            Check("阈值边界：启动已 100% 时关回默认 20%，用户原设 0% 时准确还原 0%",
                offFrom100Ok && onFromZero && offToZero,
                $"off100={offFrom100Ok}({bStartOn.DcThreshold}), on0={onFromZero}, off0={offToZero}({bZero.DcThreshold})");
        }

        // ---- 4. 读回校验失败绝不假装成功，且 DC 写失败/未生效时自动回滚 ----
        {
            var bUnconfirmedWnf = new FakePowerSaverBackend
            {
                SupportsWnf = true,
                HasBattery = true,
                IsOnAc = true,
                WnfOn = false,
                IgnoreWnfWrites = true,
            };

            using var svcWnf = new PowerSaverService(bUnconfirmedWnf, delayWait: _ => false);
            var wnfRejectOk = !svcWnf.TrySetEnergySaver(true, out var wnfErr)
                && !string.IsNullOrWhiteSpace(wnfErr)
                && !svcWnf.IsActive;

            var bUnconfirmedDc = new FakePowerSaverBackend
            {
                SupportsWnf = false,
                HasBattery = true,
                IsOnAc = false,
                BatteryPercent = 85,
                DcThreshold = 25,
                CanWriteDc = true,
                IgnoreLegacyFlagUpdates = true,
            };

            using var svcDc = new PowerSaverService(bUnconfirmedDc, delayWait: _ => false);
            var dcRollbackOk = !svcDc.TrySetEnergySaver(true, out var dcErr)
                && !string.IsNullOrWhiteSpace(dcErr)
                && !svcDc.IsActive
                && bUnconfirmedDc.DcThreshold == 25; // 已回滚回 25%

            Check("读回未确认绝不假装成功，DC 切换未生效时自动回滚原阈值",
                wnfRejectOk && dcRollbackOk,
                $"wnfReject={wnfRejectOk}, dcRollback={dcRollbackOk}(thresh={bUnconfirmedDc.DcThreshold})");
        }

        // ---- 5. PowerProvider 集成：状态、事件、BuildPeek 文案与琥珀强调色 ----
        {
            var gate = new object();
            var rawStatus = new NativeMethods.SYSTEM_POWER_STATUS
            {
                ACLineStatus = 1,
                BatteryFlag = 8,
                BatteryLifePercent = 96,
                BatteryLifeTime = -1,
            };

            var backend = new FakePowerSaverBackend
            {
                SupportsWnf = true,
                HasBattery = true,
                IsOnAc = true,
                BatteryPercent = 96,
                DcThreshold = 10,
                WnfOn = false,
            };

            using var saver = new PowerSaverService(backend, delayWait: _ => true);
            using var provider = new PowerProvider(
                airPods: null,
                powerStatusReader: () => { lock (gate) return (true, rawStatus); },
                pollInterval: TimeSpan.FromHours(1),
                powerSaver: saver);

            int statusCount = 0;
            int saverCount = 0;
            provider.StatusChanged += () => Interlocked.Increment(ref statusCount);
            provider.EnergySaverChanged += _ => Interlocked.Increment(ref saverCount);

            provider.StartAsync().GetAwaiter().GetResult();

            var peekOff = provider.BuildPeek();
            var offOk = !provider.IsEnergySaverOn
                && provider.CanToggleEnergySaver
                && provider.IsOnAcPower
                && peekOff?.Title == "Battery 96%"
                && peekOff?.Subtitle == "Charging"
                && peekOff?.AccentColor is null;

            var toggled = provider.ToggleEnergySaver();
            var peekOn = provider.BuildPeek();
            var onOk = toggled
                && provider.IsEnergySaverOn
                && Volatile.Read(ref saverCount) == 1
                && Volatile.Read(ref statusCount) == 1
                && peekOn?.Title == "Battery 96%"
                && peekOn?.Subtitle is { } sub && sub.Contains("Charging") && (sub.Contains("Energy Saver") || sub.Contains("节能模式"))
                && peekOn?.AccentColor is { } c && c.R == 0xF5 && c.G == 0xB8 && c.B == 0x2E;

            provider.Stop();
            backend.WnfOn = false;
            backend.FireChanged();
            var stopOk = Volatile.Read(ref saverCount) == 1 && Volatile.Read(ref statusCount) == 1;

            Check("PowerProvider 集成：Toggle/事件/BuildPeek 副标题与琥珀强调色联动正确",
                offOk && onOk && stopOk,
                $"off={offOk}, on={onOk}({peekOn?.Subtitle}), stop={stopOk}");
        }

        // ---- 6. 实机只读探针：验证当前 Surface Pro 8 / Windows 环境可无异常读取 ----
        {
            using var live = new PowerSaverService();
            live.Start();
            var st = live.CurrentState;
            live.Stop();

            var liveOk = !string.IsNullOrWhiteSpace(st.StatusHint)
                && (!st.HasBattery || st.BatteryPercent is >= 0 and <= 100);

            Console.WriteLine(
                $"  [实机只读] IsActive={st.IsActive}, CanToggle={st.CanToggle}, OnAC={st.IsOnAcPower}, " +
                $"SupportsAcToggle={st.SupportsAcToggle}, Battery={st.BatteryPercent?.ToString() ?? "none"}%, " +
                $"DcThreshold={st.DcThresholdPercent?.ToString() ?? "n/a"}%, Hint=\"{st.StatusHint}\"");

            Check("实机只读：真实 Windows PowerSaverService 初始化与状态读取无异常",
                liveOk,
                $"hint={st.StatusHint}, battery={st.BatteryPercent}");
        }

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private sealed class FakePowerSaverBackend : IPowerSaverBackend
    {
        public bool SupportsWnf { get; set; }
        public bool HasBattery { get; set; } = true;
        public bool IsOnAc { get; set; }
        public int? BatteryPercent { get; set; } = 80;
        public bool LegacyFlag { get; set; }
        public bool WinRtOn { get; set; }
        public bool WnfOn { get; set; }
        public uint? DcThreshold { get; set; } = 20;
        public bool CanWriteDc { get; set; } = true;

        public bool IgnoreWnfWrites { get; set; }
        public bool IgnoreLegacyFlagUpdates { get; set; }

        public int WnfSetCalls { get; private set; }
        public int DcWriteCalls { get; private set; }

        private Action? _onChanged;

        public PowerSaverHardwareSnapshot ReadSnapshot() => new(
            HasSystemPower: true,
            HasBattery: HasBattery,
            IsOnAcPower: IsOnAc,
            BatteryPercent: BatteryPercent,
            LegacyBatterySaverFlag: LegacyFlag,
            WinRtEnergySaverOn: WinRtOn,
            SupportsWnfEnergySaver: SupportsWnf,
            WnfEnergySaverOn: WnfOn,
            DcThresholdPercent: DcThreshold,
            CanWriteDcThreshold: CanWriteDc);

        public bool TrySetWnfEnergySaver(bool enable, out int errorCode)
        {
            WnfSetCalls++;
            if (!SupportsWnf)
            {
                errorCode = unchecked((int)0xC0000034);
                return false;
            }

            if (!IgnoreWnfWrites)
            {
                WnfOn = enable;
            }

            errorCode = 0;
            return true;
        }

        public bool TryReadDcThreshold(out uint threshold)
        {
            if (DcThreshold is { } v)
            {
                threshold = v;
                return true;
            }
            threshold = 0;
            return false;
        }

        public bool TryWriteDcThreshold(uint threshold, out uint errorCode)
        {
            DcWriteCalls++;
            if (!CanWriteDc)
            {
                errorCode = 5;
                return false;
            }

            DcThreshold = threshold;
            if (!IgnoreLegacyFlagUpdates && !IsOnAc && HasBattery)
            {
                LegacyFlag = threshold >= (uint)(BatteryPercent ?? 100) && threshold > 0;
            }

            errorCode = 0;
            return true;
        }

        public void Subscribe(Action onChanged) => _onChanged = onChanged;

        public void Unsubscribe() => _onChanged = null;

        public void FireChanged() => _onChanged?.Invoke();

        public void Dispose() => _onChanged = null;
    }
}
