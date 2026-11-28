using System.Text.Json;
using System.Windows.Forms;
using Microsoft.Web.WebView2.WinForms;

namespace Dashboard.Tests;

[Trait("Category", "WebViewIntegration")]
public sealed class CoreLayoutTests(CoreLayoutFixture fixture) : IClassFixture<CoreLayoutFixture>
{
    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task CorePageLayoutResponsiveFieldsAndSwitchDialog(string language, string theme)
    {
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(CorePageLayoutResponsiveFieldsAndSwitchDialog), async () =>
        {
            await session.NavigateToCoreStoppedAsync();
            Assert.Equal("true", await session.ScriptAsync($$"""
                document.documentElement.getAttribute('data-theme') === {{JsonSerializer.Serialize(theme)}} &&
                getComputedStyle(document.documentElement).colorScheme.includes({{JsonSerializer.Serialize(theme)}}) &&
                getComputedStyle(document.body).colorScheme.includes({{JsonSerializer.Serialize(theme)}})
                """));

            var evidence = TestDirectory.ReportDirectory("core-layout");
            Directory.CreateDirectory(evidence);
            // Chinese covers sidebar geometry and desktop minimum; English covers long labels
            // at wide/narrow widths and the intermediate expanded-sidebar boundary.
            var cases = language == "zh-CN"
                ? new[] { (2200, true), (2200, false), (1360, false), (1120, true), (1120, false), (640, true) }
                : new[] { (2200, true), (1500, false), (640, true) };
            foreach (var (width, collapsed) in cases)
            {
                session.SetClientSize(width, 1000);
                await session.ScriptAsync($$"""
                    (() => {
                      const key = 'config/is-sidebar-collapsed', value = '{{collapsed.ToString().ToLowerInvariant()}}';
                      const oldValue = localStorage.getItem(key);
                      localStorage.setItem(key, value);
                      window.dispatchEvent(new StorageEvent('storage', {key, oldValue, newValue: value, storageArea: localStorage}));
                      const input = document.querySelector('#core-exe');
                      input.value = 'C:/very-long-directory/'.repeat(12) + 'mihomo.exe';
                      input.dispatchEvent(new Event('input', {bubbles:true}));
                      return true;
                    })()
                    """);
                await session.UntilAsync(async () => await session.ScriptAsync($"!!document.querySelector('.home-page.sidebar-' + (matchMedia('(max-width: 768px)').matches || {collapsed.ToString().ToLowerInvariant()} ? 'collapsed' : 'expanded'))") == "true");
                await Task.Delay(400); // Finish the actual sidebar transition before geometry assertions.
                var name = $"{language}-{theme}-{width}-{(collapsed ? "collapsed" : "expanded")}";
                var before = await session.ScriptAsync(Measure);
                // Persist evidence before asserting so CI also retains the failing layout.
                await File.WriteAllTextAsync(Path.Combine(evidence, name + "-before.json"), before);
                await session.CaptureScreenshotAsync(Path.Combine(evidence, name + "-before.png"));
                using (var metrics = JsonDocument.Parse(before))
                {
                    Assert.True(metrics.RootElement.GetProperty("errors").GetArrayLength() == 0, before);
                    if (language == "zh-CN" && metrics.RootElement.GetProperty("contentWidth").GetDouble() >= 640)
                        Assert.InRange(metrics.RootElement.GetProperty("pathInset").GetDouble(), 0, 110);
                }

                session.PostWebMessage(JsonSerializer.Serialize(new
                {
                    protocolVersion = 2,
                    type = "logAppend",
                    logText = string.Join('\n', Enumerable.Range(0, 600).Select(i => $"[{i:D4}] synthetic output for scroll verification"))
                }));
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('.core-output-log').scrollHeight > document.querySelector('.core-output-log').clientHeight") == "true");
                var after = await session.ScriptAsync(Measure);
                await File.WriteAllTextAsync(Path.Combine(evidence, name + ".json"), after);
                using (var metrics = JsonDocument.Parse(after))
                {
                    Assert.True(metrics.RootElement.GetProperty("errors").GetArrayLength() == 0, after);
                    using var previous = JsonDocument.Parse(before);
                    Assert.InRange(Math.Abs(metrics.RootElement.GetProperty("outputHeight").GetDouble() - previous.RootElement.GetProperty("outputHeight").GetDouble()), 0, 1);
                }

                // A synthetic PID tests actual responsive rendering without starting a core.
                session.SendStoppedOrRunningRuntime(isRunning: true, processId: 12345);
                await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('.core-status-pid')") == "true");
                Assert.Equal("true", await session.ScriptAsync("(() => { const t=document.querySelector('.core-runtime-toolbar'), p=document.querySelector('.core-status-pid'); const s=getComputedStyle(t); const width=t.clientWidth-parseFloat(s.paddingLeft)-parseFloat(s.paddingRight); return (getComputedStyle(p).display==='none') === (width<=559) && document.querySelector('.core-status-box').title.includes('PID 12345') })()"));
                if (width == 2200 && collapsed)
                {
                    foreach (var contentWidth in new[] { 559, 560 })
                    {
                        await session.ScriptAsync($"document.querySelector('.core-runtime-toolbar').style.width='{contentWidth + 30}px'; true");
                        Assert.Equal(contentWidth == 559 ? "true" : "false", await session.ScriptAsync("getComputedStyle(document.querySelector('.core-status-pid')).display==='none'"));
                    }
                    await session.ScriptAsync("document.querySelector('.core-runtime-toolbar').style.width=''; true");
                }
                session.SendStoppedOrRunningRuntime(isRunning: false, processId: null);
                await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('.core-status-pid')") == "true");
                await session.CaptureScreenshotAsync(Path.Combine(evidence, name + ".png"), representative: collapsed && width is 2200 or 640);
                await session.ScriptAsync("document.querySelector('.core-content').parentElement.scrollTop = 250; true");
                Assert.Equal("true", await session.ScriptAsync("Math.abs(document.querySelector('.core-toolbar').getBoundingClientRect().top - 12) < 2"));
                await session.ScriptAsync("document.querySelector('.core-content').parentElement.scrollTop = 0; true");

                if (collapsed && width is 2200 or 640)
                {
                    await session.ScriptAsync("document.querySelector('.core-top-button.btn-primary').click(); true");
                    await Task.Delay(100);
                    Assert.Equal("true", await session.ScriptAsync("(() => { const d=document.querySelector('[data-testid=switch-core-dialog]'); const r=d.querySelector('.core-profile-dialog').getBoundingClientRect(); const b=d.querySelector('.modal-action .btn-primary').getBoundingClientRect(); return d.open && d.matches(':modal') && r.left>=0 && r.right<=innerWidth && b.bottom<=innerHeight && b.right<=r.right })()"));
                    if (width == 2200)
                    {
                        await session.ScriptAsync("const i=document.querySelector('#core-switch-exe'); i.value='C:/unsaved-target.exe'; i.dispatchEvent(new Event('input',{bubbles:true})); true");
                        var original = session.Host.BuildState(false);
                        var profiles = new Dictionary<string, CoreProfileState>(original.Profiles);
                        profiles["sing-box"] = profiles["sing-box"] with { Revision = profiles["sing-box"].Revision + 1, ExePath = "C:/remote-target.exe" };
                        session.SendStateWithProfiles(profiles);
                        await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('[data-testid=reload-dialog-draft]')") == "true");
                        foreach (var confirm in new[] { false, true })
                        {
                            await session.ScriptAsync("document.querySelector('[data-testid=reload-dialog-draft]').click(); true");
                            await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('[data-testid=reload-draft-confirmation]')") == "true");
                            Assert.Equal("true", await session.ScriptAsync("(() => { const p=document.querySelector('[data-testid=reload-draft-confirmation]'), b=p.querySelector('button'), r=b.getBoundingClientRect(); b.focus(); return p.closest('dialog').matches(':modal') && document.activeElement===b && b.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2)) })()"));
                            await session.ScriptAsync($"document.querySelectorAll('[data-testid=reload-draft-confirmation] button')[{(confirm ? 1 : 0)}].click(); true");
                            await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('[data-testid=reload-draft-confirmation]')") == "true");
                            Assert.Equal(confirm ? "C:/remote-target.exe" : "C:/unsaved-target.exe", JsonSerializer.Deserialize<string>(await session.ScriptAsync("document.querySelector('#core-switch-exe').value")));
                        }
                    }
                    await session.CaptureScreenshotAsync(Path.Combine(evidence, name + "-switch.png"));
                    await session.ScriptAsync("document.querySelector('[data-testid=switch-core-dialog] .modal-action .dashboard-action-btn').click(); true");
                    await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('[data-testid=switch-core-dialog]')") == "true");
                }
            }

            session.SetClientSize(2200, 1000);
            await session.ScriptAsync("location.hash='#/core?scrollTo=connectionSettings'; true");
            await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('#core-settings-connectionSettings .settings-grid')") == "true");
            await Task.Delay(500); // Finish the user-visible smooth scroll.
            Assert.Equal("true", await session.ScriptAsync("(() => { const r=document.querySelector('#core-settings-connectionSettings').getBoundingClientRect(); return r.top>=document.querySelector('.core-toolbar').getBoundingClientRect().bottom && r.top<innerHeight })()"));
            // Regression: opening a target editor used to remove the background
            // profile/log block and clamp scrollTop from 240 to zero.
            Assert.Equal("240", await session.ScriptAsync("(() => { const page=document.querySelector('.core-content').parentElement; page.scrollTop=240; window.__uiBeforeSwitch={panel:document.querySelector('.core-layout'),value:document.querySelector('#core-exe').value}; return page.scrollTop })()"));
            await session.ScriptAsync("document.querySelector('.core-top-button.btn-primary').click(); true");
            await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('[data-testid=switch-core-dialog]')") == "true");
            Assert.Equal("true", await session.ScriptAsync("(() => { const ids=[...document.querySelectorAll('[id]')].map(e=>e.id); return document.querySelector('.core-layout')===window.__uiBeforeSwitch.panel && document.querySelector('#core-exe').value===window.__uiBeforeSwitch.value && new Set(ids).size===ids.length && document.querySelector('.core-content').parentElement.scrollTop===240 })()"));
            await session.ScriptAsync("document.querySelector('[data-testid=switch-core-dialog] .modal-action .dashboard-action-btn').click(); true");
            await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('[data-testid=switch-core-dialog]') && document.activeElement===document.querySelector('.core-top-button.btn-primary')") == "true");
            Assert.Equal("240", await session.ScriptAsync("document.querySelector('.core-content').parentElement.scrollTop"));
            await File.WriteAllTextAsync(Path.Combine(evidence, $"switch-scroll-{language}.json"), "{\"before\":240,\"after\":240,\"backgroundRetained\":true,\"focusReturned\":true}");
            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task ToolbarsPreserveComboboxSizingWindowActionsAndStoppedSessionGate(string language, string theme)
    {
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(ToolbarsPreserveComboboxSizingWindowActionsAndStoppedSessionGate), async () =>
        {
            await session.NavigateToCoreStoppedAsync();
            var evidence = TestDirectory.ReportDirectory("core-layout");
            Directory.CreateDirectory(evidence);
            var proxiesRequestsBefore = session.Api.Requests.GetValueOrDefault("/proxies");
            var providersRequestsBefore = session.Api.Requests.GetValueOrDefault("/providers/proxies");

            // Shared SelectInput remains upstream-owned; verify the desktop
            // consumer's size on all three affected toolbars, not CSS strings.
            session.SetClientSize(1360, 1000);
            foreach (var route in new[] { "proxies", "connections", "logs" })
            {
                await session.ScriptAsync($"window.__previousToolbar=document.querySelector('.ctrls-bar'); location.hash='#/{route}'; true");
                // The previous page can still have a combobox during out-in
                // transitions. Require its DOM to leave and the new page to settle.
                await session.UntilAsync(async () => await session.ScriptAsync("!window.__previousToolbar?.isConnected && !!document.querySelector('.ctrls-bar [role=combobox]') && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
                var controls = await session.ScriptAsync("""
                    (() => {
                      const bar=document.querySelector('.ctrls-bar'), root=bar.parentElement.parentElement;
                      const probe=document.createElement('div'); probe.style.paddingTop='env(safe-area-inset-top, 0px)'; root.appendChild(probe);
                      const inset=parseFloat(getComputedStyle(probe).paddingTop); probe.remove();
                      return JSON.stringify({inset,paddingTop:parseFloat(getComputedStyle(root).paddingTop),top:bar.getBoundingClientRect().top,
                        controls:[...bar.querySelectorAll('[role=combobox]')].map(e=>({height:e.getBoundingClientRect().height,radius:parseFloat(getComputedStyle(e).borderRadius)}))});
                    })()
                    """);
                var json = JsonSerializer.Deserialize<string>(controls)!;
                await File.WriteAllTextAsync(Path.Combine(evidence, $"toolbar-{route}-{language}.json"), json);
                await session.CaptureScreenshotAsync(Path.Combine(evidence, $"toolbar-{route}-{language}.png"));
                using var measured = JsonDocument.Parse(json);
                Assert.Equal(0, measured.RootElement.GetProperty("inset").GetDouble());
                Assert.InRange(measured.RootElement.GetProperty("paddingTop").GetDouble(), 11.5, 12.5);
                Assert.InRange(measured.RootElement.GetProperty("top").GetDouble(), 11.5, 12.5);
                Assert.Equal(route == "logs" ? 2 : 1, measured.RootElement.GetProperty("controls").GetArrayLength());
                foreach (var control in measured.RootElement.GetProperty("controls").EnumerateArray())
                {
                    Assert.InRange(control.GetProperty("height").GetDouble(), 35.5, 36.5);
                    Assert.InRange(control.GetProperty("radius").GetDouble(), 7.5, 8.5);
                }

                // A narrow desktop layout keeps real window actions reachable
                // while preserving compact navigation and toolbar input space.
                session.SetClientSize(640, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync("innerWidth<700 && !!document.querySelector('.tab-bar') && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
                Assert.Equal("true", await session.ScriptAsync("""
                    (() => {
                      const bar=document.querySelector('.ctrls-bar'), row=bar.parentElement;
                      const buttons=[...row.querySelectorAll('button')].filter(e=>['最小化','最大化','还原','关闭'].includes(e.getAttribute('aria-label')));
                      const br=bar.getBoundingClientRect();
                      return buttons.length===3 && buttons.every(e=>{
                        const r=e.getBoundingClientRect(), hit=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);
                        return r.width>0 && r.left>=br.right-1 && r.right<=innerWidth && r.top>=0 && r.bottom<=innerHeight && !!hit && (hit===e || e.contains(hit));
                      });
                    })()
                    """));
                session.SetClientSize(1360, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync("innerWidth>1300 && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
            }

            // Visiting the real proxies page must not bypass the stopped-session gate.
            Assert.Equal(proxiesRequestsBefore, session.Api.Requests.GetValueOrDefault("/proxies"));
            Assert.Equal(providersRequestsBefore, session.Api.Requests.GetValueOrDefault("/providers/proxies"));
            // Verify the solid toolbar variant against the built CSS, including its cascade.
            Assert.Equal("true", await session.ScriptAsync("(() => { const bar=document.querySelector('.ctrls-bar'); const plain=getComputedStyle(bar).borderRadius; bar.classList.add('ctrls-bar-solid'); try { const solid=getComputedStyle(bar); return parseFloat(plain)===0 && parseFloat(solid.borderRadius)>0 && solid.boxShadow!=='none'; } finally { bar.classList.remove('ctrls-bar-solid'); } })()"));
            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task BackendSettingsRenderErrorRecoveryTunStackReadOnlyAndAuthStates(string language, string theme)
    {
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(BackendSettingsRenderErrorRecoveryTunStackReadOnlyAndAuthStates), async () =>
        {
            await session.NavigateToCoreStoppedAsync();
            session.SetClientSize(1360, 1000);
            var evidence = TestDirectory.ReportDirectory("core-layout");
            Directory.CreateDirectory(evidence);

            // Render error/unknown/read-only states through the real API and
            // v2 session owner, using only our ephemeral synthetic service.
            var stackLabel = language == "zh-CN" ? "TUN 协议栈" : "TUN stack";
            var stackHelp = language == "zh-CN" ? "切换协议栈会重建 TUN，可能中断连接。" : "Changing the stack rebuilds TUN and may interrupt connections.";
            var stackSelector = $"#core-settings-connectionSettings [role=combobox][aria-label=\"{stackLabel}\"]";

            async Task EnsureConnectionSettingsExpandedAsync()
            {
                await session.ScriptAsync("(() => { const toggle=document.querySelector('[data-testid=settings-toggle]'); if (toggle?.getAttribute('aria-expanded')==='false') toggle.click(); return true; })()");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('[data-testid=settings-toggle]')?.getAttribute('aria-expanded')==='true' && !!document.querySelector('#core-settings-connectionSettings .settings-grid')") == "true");
            }

            async Task<string> RecordBackendStateAsync(string name)
            {
                await session.UntilAsync(async () => await session.ScriptAsync("!document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
                var json = await session.ScriptAsync($$"""
                    (() => {
                      const root=document.querySelector('#core-settings-backendSettings');
                      const select=document.querySelector({{JsonSerializer.Serialize(stackSelector)}});
                      const rect=e=>{const r=e.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,width:r.width,height:r.height};};
                      let stack=null;
                      if (select) {
                        const row=select.closest('.setting-item'),label=row.querySelector('.setting-item-label');
                        const card=row.closest('.settings-grid'),r=rect(row),c=rect(card),s=rect(select),l=rect(label);
                        stack={value:select.textContent.trim(),disabled:select.disabled,label:label.textContent.trim(),help:select.getAttribute('aria-description'),row:r,select:s,labelRect:l,
                          bounded:r.left>=c.left-1 && r.right<=c.right+1 && s.left>=r.left-1 && s.right<=r.right+1 && l.right<=s.left+1 &&
                            [s,l].every(box=>box.top>=r.top-1 && box.bottom<=r.bottom+1) && row.scrollWidth<=row.clientWidth+1 && label.scrollWidth<=label.clientWidth+1 &&
                            r.top>=0 && r.bottom<=innerHeight};
                      }
                      return {text:root.innerText,stack,controls:[...root.querySelectorAll('input[type=checkbox]')].map(e=>({label:e.getAttribute('aria-label'),checked:e.checked,disabled:e.disabled}))};
                    })()
                    """);
                await File.WriteAllTextAsync(Path.Combine(evidence, $"backend-{name}-{language}.json"), json);
                await session.CaptureScreenshotAsync(Path.Combine(evidence, $"backend-{name}-{language}.png"), representative: name.StartsWith("tun-stack-640", StringComparison.Ordinal));
                return json;
            }

            session.Api.ConfigStatusCode = 404; // permanent read failure; no background retry races
            session.Api.ConfigResponse = new { message = "fixture API denied <img src=x>" };
            session.SendBackendState();
            await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('#core-settings-backendSettings [role=alert]')") == "true");
            Assert.Equal("true", await session.ScriptAsync("document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]').length===0 && !document.querySelector('#core-settings-backendSettings [role=alert] img') && document.querySelector('#core-settings-backendSettings [role=alert]').textContent.includes('fixture API denied <img src=x>')"));
            await RecordBackendStateAsync("error");

            var readsBeforeRetry = session.Api.Requests.GetValueOrDefault("/configs");
            session.Api.ConfigStatusCode = 200;
            session.Api.ConfigResponse = null;
            await session.ScriptAsync("document.querySelector('#core-settings-backendSettings [role=alert] button').click(); true");
            await session.UntilAsync(async () => await session.ScriptAsync("document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]').length===2") == "true");
            Assert.True(session.Api.Requests.GetValueOrDefault("/configs") > readsBeforeRetry);
            Assert.Equal("true", await session.ScriptAsync("[...document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]')].every(e=>!e.checked&&!e.disabled)"));
            await RecordBackendStateAsync("recovered");

            if (!session.BaselineEvidence)
            {
                // The stack remains available even when the API reports no numeric port fields.
                session.Api.ConfigResponse = new Dictionary<string, object> { ["mode"] = "rule", ["allow-lan"] = false, ["tun"] = new { enable = false, stack = "System" } };
                session.SendBackendState();
                await EnsureConnectionSettingsExpandedAsync();
                await session.UntilAsync(async () => await session.ScriptAsync($"!!document.querySelector({JsonSerializer.Serialize(stackSelector + "[aria-description]:not(:disabled)")})") == "true");
                foreach (var width in new[] { 1500, 640 })
                {
                    session.SetFormSize(width, 1000);
                    await session.UntilAsync(async () => await session.ScriptAsync($"innerWidth==={width}") == "true");
                    await session.ScriptAsync($"document.querySelector({JsonSerializer.Serialize(stackSelector)}).closest('.setting-item').scrollIntoView({{block:'center'}}); new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))");
                    var json = await RecordBackendStateAsync($"tun-stack-{width}");
                    using var measured = JsonDocument.Parse(json);
                    var stack = measured.RootElement.GetProperty("stack");
                    Assert.Equal("system", stack.GetProperty("value").GetString());
                    Assert.False(stack.GetProperty("disabled").GetBoolean());
                    Assert.Contains(stackLabel, stack.GetProperty("label").GetString());
                    Assert.Equal(stackHelp, stack.GetProperty("help").GetString());
                    Assert.True(stack.GetProperty("bounded").GetBoolean(), json);
                    foreach (var box in new[] { "select", "labelRect" })
                    {
                        Assert.True(stack.GetProperty(box).GetProperty("width").GetDouble() > 0, json);
                        Assert.True(stack.GetProperty(box).GetProperty("height").GetDouble() > 0, json);
                    }
                }
                session.SetClientSize(1360, 1000);
                session.Api.ConfigResponse = null;
                session.SendBackendState();
                await EnsureConnectionSettingsExpandedAsync();
                await session.UntilAsync(async () => await session.ScriptAsync($"document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]').length===2 && !document.querySelector({JsonSerializer.Serialize(stackSelector)})") == "true");
            }

            if (language == "en-US")
            {
                // Feed real connection frames through each core's session; measure the
                // speed and text boxes, since a clipped ancestor can hide overflow.
                var downloadLayouts = new List<string>();
                foreach (var kind in Enum.GetValues<CoreKind>())
                {
                    var coreName = kind == CoreKind.SingBox ? "sing-box" : "mihomo";
                    var longName = string.Concat(Enumerable.Repeat("long-routing-group-", 20));
                    session.Api.ConnectionsResponse = tick => Enumerable.Range(0, 4).Select(i => (object)new
                    {
                        id = $"download-{coreName}-{i}",
                        upload = 0L,
                        download = (long)tick * (i + 1) * 8 * 1024 * 1024,
                        start = "2026-09-01T00:00:00Z",
                        chains = new[] { coreName + "-node-" + longName, "selector-" + longName, "fallback-" + longName },
                        rule = "DomainSuffix",
                        rulePayload = longName + ".example",
                        metadata = new
                        {
                            network = "tcp",
                            type = coreName + "-" + longName,
                            sourceIP = "192.0.2.1",
                            sourcePort = "10000",
                            destinationIP = "198.51.100.1",
                            destinationPort = "443",
                            host = coreName + "-" + longName + ".example",
                            process = "fixture.exe"
                        }
                    }).ToArray();
                    session.SendBackendState(kind == CoreKind.SingBox ? false : null);
                    await session.UntilAsync(async () => await session.ScriptAsync("(() => { const card=document.querySelector('#core-settings-backendSettings .grid-rows-4'); return card?.children.length===4 && [...card.children].every(row=>row.innerText.includes(" + JsonSerializer.Serialize(coreName + "-") + ") && row.lastElementChild.textContent.includes('MB')); })()") == "true");
                    foreach (var width in new[] { 640, 1500 })
                    {
                        session.SetFormSize(width, 1000);
                        await session.UntilAsync(async () => await session.ScriptAsync($"innerWidth==={width}") == "true");
                        await session.ScriptAsync("document.querySelector('#core-settings-backendSettings .grid-rows-4').scrollIntoView({block:'center'}); new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))");
                        var measurement = JsonSerializer.Deserialize<string>(await session.ScriptAsync("""
                            (() => {
                              const card=document.querySelector('#core-settings-backendSettings .grid-rows-4');
                              const box=e=>{const r=e.getBoundingClientRect();return {left:r.left,right:r.right,width:r.width,client:e.clientWidth,scroll:e.scrollWidth}};
                              const rows=[...card.children].map(row=>{
                                const speed=row.lastElementChild, text=row.children[1], style=getComputedStyle(row);
                                const spans=[...text.querySelectorAll('span')].filter(e=>e.textContent!=='->');
                                const r=box(row), s=box(speed), c=box(card);
                                return {row:r,speed:s,text:box(text),paddingLeft:parseFloat(style.paddingLeft),paddingRight:parseFloat(style.paddingRight),
                                  fields:spans.map(e=>({text:e.textContent.trim(),...box(e),overflow:getComputedStyle(e).overflowX,textOverflow:getComputedStyle(e).textOverflow})),
                                  bounded:r.left>=c.left-1 && r.right<=c.right+1 && row.scrollWidth<=row.clientWidth+1 && s.width>0 && s.left>=r.left+parseFloat(style.paddingLeft)-1 && s.right<=r.right-parseFloat(style.paddingRight)+1};
                              });
                              return JSON.stringify({viewport:innerWidth,card:box(card),rows});
                            })()
                            """))!;
                        await File.WriteAllTextAsync(Path.Combine(evidence, $"downloads-{coreName}-{width}.json"), measurement);
                        await session.CaptureScreenshotAsync(Path.Combine(evidence, $"downloads-{coreName}-{width}.png"), representative: true);
                        downloadLayouts.Add(measurement);
                    }
                }
                session.Api.ConnectionsResponse = null;
                session.SetClientSize(1360, 1000);
                foreach (var measurement in downloadLayouts)
                {
                    using var layout = JsonDocument.Parse(measurement);
                    foreach (var row in layout.RootElement.GetProperty("rows").EnumerateArray())
                    {
                        Assert.True(row.GetProperty("bounded").GetBoolean(), "Current downloads overflow: " + measurement);
                        foreach (var field in row.GetProperty("fields").EnumerateArray())
                        {
                            Assert.True(field.GetProperty("width").GetDouble() > 0, "Download text disappeared: " + measurement);
                            Assert.True(field.GetProperty("scroll").GetDouble() > field.GetProperty("client").GetDouble(), "Long download text was not constrained: " + measurement);
                            Assert.Equal("ellipsis", field.GetProperty("textOverflow").GetString());
                        }
                    }
                }
            }

            session.Api.ConfigResponse = new { tun = new { } };
            session.SendBackendState();
            var unknownLabel = language == "zh-CN" ? "状态未知" : "Unknown state";
            await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('#core-settings-backendSettings').textContent.includes(" + JsonSerializer.Serialize(unknownLabel) + ")") == "true");
            Assert.Equal("0", await session.ScriptAsync("document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]').length"));
            await RecordBackendStateAsync("unknown");

            foreach (var enabled in new[] { false, true })
            {
                session.Api.ConfigStatusCode = 404;
                session.Api.ConfigResponse = new { message = "fixture read-only API failure" };
                session.SendBackendState(enabled);
                var expected = enabled ? "true" : "false";
                await session.UntilAsync(async () => await session.ScriptAsync("(() => { const root=document.querySelector('#core-settings-backendSettings'), inputs=root.querySelectorAll('input[type=checkbox]'); return inputs.length===1 && inputs[0].disabled && inputs[0].checked===" + expected + " && !!root.querySelector('[role=alert]') })()") == "true");
                await RecordBackendStateAsync("read-only-" + expected);
                if (!session.BaselineEvidence)
                {
                    session.Api.ConfigStatusCode = 200;
                    session.Api.ConfigResponse = new Dictionary<string, object> { ["allow-lan"] = false, ["tun"] = new { enable = !enabled, stack = "Mixed" } };
                    session.SendBackendState(enabled);
                    await EnsureConnectionSettingsExpandedAsync();
                    await session.UntilAsync(async () => await session.ScriptAsync("(() => { const root=document.querySelector('#core-settings-backendSettings'), inputs=root.querySelectorAll('input[type=checkbox]'); return inputs.length===2 && inputs[0].disabled && inputs[0].checked===" + expected + " && !root.querySelector('[role=alert]') })()") == "true");
                    var json = await RecordBackendStateAsync("read-only-reported-stack-" + expected);
                    using var measured = JsonDocument.Parse(json);
                    Assert.Equal(JsonValueKind.Null, measured.RootElement.GetProperty("stack").ValueKind);
                    Assert.True(measured.RootElement.GetProperty("controls")[0].GetProperty("disabled").GetBoolean());
                    Assert.Equal(enabled, measured.RootElement.GetProperty("controls")[0].GetProperty("checked").GetBoolean());
                }
            }

            foreach (var status in new[] { "unauthorized", "unreachable" })
            {
                session.SendBackendState(apiStatus: status);
                var message = (status, language) switch
                {
                    ("unauthorized", "zh-CN") => "鉴权失败",
                    ("unreachable", "zh-CN") => "无法连接",
                    ("unauthorized", _) => "Authentication failed",
                    _ => "Unreachable"
                };
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('#core-settings-backendSettings [role=alert]')?.textContent.includes(" + JsonSerializer.Serialize(message) + ")") == "true");
                await RecordBackendStateAsync(status);
            }

            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task OverviewRuleHitChartLoadsOnFirstVisit(string language, string theme)
    {
        if (!CoreLayoutFixture.FullComparison && language != "en-US") return;
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(OverviewRuleHitChartLoadsOnFirstVisit), async () =>
        {
            var rulesRequestsBefore = session.Api.Requests.GetValueOrDefault("/rules");
            await session.PreparePilotSessionAsync(forceReload: true);
            // Observe native canvas painting before Overview mounts, without first populating rules on /rules.
            await session.ScriptAsync("""
                (() => {
                  const paint=window.__ruleChartPaint={labels:[],fills:0,colors:[],errors:[]};
                  const canvas=CanvasRenderingContext2D.prototype, gradient=CanvasGradient.prototype;
                  const fillText=canvas.fillText, fill=canvas.fill, addColorStop=gradient.addColorStop;
                  canvas.fillText=function(...args) { const result=fillText.apply(this,args); paint.labels.push(String(args[0])); return result; };
                  canvas.fill=function(...args) { const result=fill.apply(this,args); paint.fills++; return result; };
                  gradient.addColorStop=function(...args) {
                    paint.colors.push(args[1]);
                    try { return addColorStop.apply(this,args); }
                    catch(error) { paint.errors.push(String(error)); throw error; }
                  };
                  window.addEventListener('error',event=>paint.errors.push(event.message));
                  window.addEventListener('unhandledrejection',event=>paint.errors.push(String(event.reason)));
                  return true;
                })()
                """);
            session.SetClientSize(1500, 1000);
            await session.ScriptAsync("location.hash='#/overview'; true");
            const string ruleChartMeasure = """
                (() => ({...window.__ruleChartPaint,route:location.hash,text:document.querySelector('.home-page')?.innerText,
                  canvases:[...document.querySelectorAll('canvas')].map(canvas=>({width:canvas.width,height:canvas.height,
                    visibleWidth:canvas.getBoundingClientRect().width,visibleHeight:canvas.getBoundingClientRect().height}))}))()
                """;
            string chartJson;
            try
            {
                await session.UntilAsync(async () => await session.ScriptAsync("['2','10','1234567'].every(value=>window.__ruleChartPaint.labels.includes(value))") == "true");
            }
            finally
            {
                await session.ScriptAsync($"window.__ruleChartPaint.rulesRequests={session.Api.Requests.GetValueOrDefault("/rules")}; true");
                chartJson = await session.RecordPilotAsync("overview-rule-hit-first-visit", ruleChartMeasure, representative: true);
            }
            using (var chart = JsonDocument.Parse(chartJson))
            {
                Assert.True(session.Api.Requests.GetValueOrDefault("/rules") > rulesRequestsBefore, chartJson);
                Assert.True(chart.RootElement.GetProperty("errors").GetArrayLength() == 0, chartJson);
                Assert.True(chart.RootElement.GetProperty("fills").GetInt32() > 0, chartJson);
                var canvas = Assert.Single(chart.RootElement.GetProperty("canvases").EnumerateArray());
                foreach (var dimension in new[] { "width", "height", "visibleWidth", "visibleHeight" })
                    Assert.True(canvas.GetProperty(dimension).GetDouble() > 0, chartJson);
            }
            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task LogsAndRulesTablesPreserveFixedColumnsAndTooltips(string language, string theme)
    {
        if (!CoreLayoutFixture.FullComparison && language != "en-US") return;
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(LogsAndRulesTablesPreserveFixedColumnsAndTooltips), async () =>
        {
            await session.PreparePilotSessionAsync();
            // Both widths retain real fixed-column and clipping checks, including narrow overflow.
            await session.ScriptAsync("location.hash='#/logs'; true");
            await session.UntilAsync(async () => await session.ScriptAsync("[...document.querySelectorAll('table tbody tr')].filter(r=>r.textContent.includes('pilot-log')).length>=3 && document.querySelector('table').textContent.includes('long payload') && document.querySelector('table').textContent.includes('failed to resolve')") == "true");
            foreach (var width in new[] { 1500, 640 })
            {
                session.SetClientSize(width, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync(width == 1500 ? "innerWidth>1400" : "innerWidth<700") == "true");
                var json = await session.RecordPilotAsync($"logs-{width}-populated", PilotTableMeasure, representative: width == 640);
                using var metrics = JsonDocument.Parse(json);
                Assert.Equal(4, metrics.RootElement.GetProperty("headers").GetArrayLength());
                Assert.True(metrics.RootElement.GetProperty("rows").GetArrayLength() >= 3, json);
                Assert.All(metrics.RootElement.GetProperty("rows").EnumerateArray(), row =>
                    Assert.Matches(@"\d{2}:\d{2}:\d{2}", row.GetProperty("cells")[1].GetProperty("text").GetString()!));
                if (session.BaselineEvidence) continue;
                Assert.Equal("fixed", metrics.RootElement.GetProperty("tableLayout").GetString());
                var headers = metrics.RootElement.GetProperty("headers").EnumerateArray().ToArray();
                Assert.InRange(headers[0].GetProperty("rect").GetProperty("width").GetDouble(), 63, 65);
                Assert.InRange(headers[1].GetProperty("rect").GetProperty("width").GetDouble(), 159, 161);
                Assert.InRange(headers[2].GetProperty("rect").GetProperty("width").GetDouble(), 95, 97);
                Assert.True(headers[3].GetProperty("rect").GetProperty("width").GetDouble() > 200, json);
                Assert.True(metrics.RootElement.GetProperty("rows").EnumerateArray().Any(r => r.GetProperty("cells")[3].GetProperty("clipped").GetBoolean()), json);
            }

            session.SetClientSize(1500, 1000);
            await session.ScriptAsync("location.hash='#/rules'; true");
            await session.UntilAsync(async () => await session.ScriptAsync("[...document.querySelectorAll('table tbody tr')].filter(r=>r.textContent.includes('pilot-')).length===3") == "true");
            var hitLabel = language == "zh-CN" ? "命中" : "Hits";
            var missLabel = language == "zh-CN" ? "未命中" : "Misses";
            var ruleMetrics = await session.RecordPilotAsync("rules-1500-populated", PilotTableMeasure);
            using (var metrics = JsonDocument.Parse(ruleMetrics))
            {
                var headers = metrics.RootElement.GetProperty("headers").EnumerateArray().Select(h => h.GetProperty("text").GetString()).ToArray();
                Assert.Equal(1, headers.Count(h => h == hitLabel));
                Assert.Equal(1, headers.Count(h => h == missLabel));
                Assert.True(Array.IndexOf(headers, hitLabel) < Array.IndexOf(headers, missLabel), ruleMetrics);
            }
            Assert.Equal("true", await session.ScriptAsync("[...document.querySelectorAll('table tbody tr')].filter(r=>r.textContent.includes('pilot-')).every(r=>r.cells[5].textContent.includes('01-02 03:04') && r.cells[5].querySelector('.text-xs')?.getBoundingClientRect().width>0)"));
            if (!session.BaselineEvidence)
            {
                await session.ScriptAsync("[...document.querySelectorAll('table tbody tr')].find(r=>r.textContent.includes('pilot-large.example')).cells[5].firstElementChild.setAttribute('data-pilot-hit',''); true");
                await session.PointerAsync("[data-pilot-hit]", click: false);
                await session.UntilAsync(async () => await session.ScriptAsync("[...document.querySelectorAll('[role=tooltip]')].some(e=>getComputedStyle(e).visibility==='visible' && e.textContent.includes('2025-01-02 03:04:05'))") == "true");
                await session.RecordPilotAsync("rules-1500-numeric-tooltip", PilotTableMeasure, representative: true);
                Assert.Equal("true", await session.ScriptAsync("(() => { const td=document.querySelector('[data-pilot-hit]').closest('td'), tip=[...document.querySelectorAll('[role=tooltip]')].find(e=>getComputedStyle(e).visibility==='visible'); return !td.hasAttribute('title') && tip.getBoundingClientRect().width>0; })()"));
                await session.PointerAsync(".ctrls-bar", click: false);
            }
            if (session.FullComparison)
            {
                session.SetClientSize(640, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync("innerWidth<700") == "true");
                await session.RecordPilotAsync("rules-640-populated", PilotTableMeasure);
            }

            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task ConnectionsTablePreservesDensitySearchScopeAndPopovers(string language, string theme)
    {
        if (!CoreLayoutFixture.FullComparison && language != "en-US") return;
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(ConnectionsTablePreservesDensitySearchScopeAndPopovers), async () =>
        {
            await session.PreparePilotSessionAsync();
            // Sorting/search semantics live in frontend tests; exercise browser geometry and host saves once.
            session.Api.Rows = 100;
            await session.ScriptAsync("location.hash='#/connections'; true");
            await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('.ctrls-bar input[placeholder*=Regex]') && !!document.querySelector('table tbody') && document.querySelector('table tbody').textContent.includes('fixture.example')") == "true");

            async Task SetConnectionSearchAsync(string value)
            {
                await session.ScriptAsync($$"""
                    (() => { const input=document.querySelector('.ctrls-bar input[placeholder*="Regex"]');
                      input.value={{JsonSerializer.Serialize(value)}}; input.dispatchEvent(new Event('input',{bubbles:true})); return true; })()
                    """);
            }

            foreach (var width in new[] { 1500, 640 })
            {
                session.SetClientSize(width, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync(width == 1500 ? "innerWidth>1400 && !!document.querySelector('.ctrls-search')" : "innerWidth<700 && !document.querySelector('.ctrls-search')") == "true");
                if (!session.BaselineEvidence)
                {
                    foreach (var (size, expectedHeight) in new[] { ("small", 36), ("large", 40) })
                    {
                        await session.ScriptAsync($$"""
                            (() => { const key='config/connection-table-size',oldValue=localStorage.getItem(key),value={{JsonSerializer.Serialize(size)}};
                              localStorage.setItem(key,value);window.dispatchEvent(new StorageEvent('storage',{key,oldValue,newValue:value,storageArea:localStorage}));return true; })()
                            """);
                        await session.RestorePilotSessionAfterPreferenceSaveAsync();
                        await session.UntilAsync(async () => await session.ScriptAsync("[...document.querySelectorAll('table tbody tr')].filter(r=>r.cells.length>1).length>=2") == "true");
                        var beforeScroll = await session.RecordPilotAsync($"connections-{width}-{size}-rows", PilotTableMeasure);
                        AssertConnectionDensity(beforeScroll, expectedHeight);
                        await session.ScriptAsync("(() => { const scroll=document.querySelector('table').closest('.overflow-auto');scroll.scrollTop=800;return new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve))); })()");
                        await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('table').closest('.overflow-auto').scrollTop>0 && [...document.querySelectorAll('table tbody tr')].filter(r=>r.cells.length>1).length>=2") == "true");
                        var afterScroll = await session.RecordPilotAsync($"connections-{width}-{size}-scrolled", PilotTableMeasure);
                        AssertConnectionDensity(afterScroll, expectedHeight);
                        using (var measured = JsonDocument.Parse(afterScroll))
                            Assert.True(measured.RootElement.GetProperty("scrollState").GetProperty("top").GetDouble() > 0, afterScroll);
                        Assert.Equal("true", await session.ScriptAsync("""
                            (() => { const table=document.querySelector('table'),scroll=table.closest('.overflow-auto').getBoundingClientRect(),header=table.querySelector('thead').getBoundingClientRect();
                              const cell=[...table.querySelectorAll('tbody tr')].filter(r=>r.cells.length>1).flatMap(r=>[...r.cells]).find(c=>{
                                const rect=c.getBoundingClientRect();return c.textContent.includes('fixture.example') && rect.top>=header.bottom && rect.bottom<=Math.min(scroll.bottom,innerHeight);});
                              cell?.setAttribute('data-density-cell','');return !!cell; })()
                            """));
                        await session.PointerAsync("[data-density-cell]");
                        await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('.modal-open [id=dialog-title]') && document.querySelector('.modal-open').textContent.includes('fixture.example')") == "true");
                        await session.PointerAsync(".modal-open button[aria-label=close]");
                        await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('.modal-open')") == "true");
                        await session.ScriptAsync("document.querySelector('table').closest('.overflow-auto').scrollTop=0; true");
                    }
                }
                var searchMetrics = await session.RecordPilotAsync($"connections-{width}-visible-scope", PilotSearchMeasure);
                if (session.BaselineEvidence) continue;
                using (var metrics = JsonDocument.Parse(searchMetrics))
                    Assert.True(metrics.RootElement.GetProperty("errors").GetArrayLength() == 0, searchMetrics);
                // Narrow geometry still hit-tests the funnel; repeat its save/remount sequence only for comparison.
                if (width == 640 && !session.FullComparison) continue;
                Assert.Equal("false", JsonSerializer.Deserialize<string>(await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]').getAttribute('aria-pressed')")));
                var visibleLabel = await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]').getAttribute('aria-label')");
                await SetConnectionSearchAsync("fixture.exe"); // Process is deliberately absent from visible columns.
                await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('table tbody').textContent.includes('fixture.example')") == "true");
                if (session.FullComparison) await session.RecordPilotAsync($"connections-{width}-hidden-process-excluded", PilotSearchMeasure);
                await session.PointerAsync(".ctrls-bar button[aria-pressed]");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]').getAttribute('aria-pressed')==='true' && localStorage.getItem('config/search-hidden-columns')==='true'") == "true");
                Assert.NotEqual(visibleLabel, await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]').getAttribute('aria-label')"));
                await session.RestorePilotSessionAfterPreferenceSaveAsync();
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('table tbody').textContent.includes('fixture.example')") == "true");
                Assert.Equal("true", session.Host.Preferences["config/search-hidden-columns"]);
                var enabledMetrics = await session.RecordPilotAsync($"connections-{width}-hidden-process-included", PilotSearchMeasure, representative: width == 1500);
                using (var metrics = JsonDocument.Parse(enabledMetrics))
                    Assert.True(metrics.RootElement.GetProperty("errors").GetArrayLength() == 0, enabledMetrics);
                // A route remount must retain both the button state and the chosen scope.
                await session.ScriptAsync("location.hash='#/logs'; true");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('table')?.textContent.includes('pilot-log')") == "true");
                await session.ScriptAsync("location.hash='#/connections'; true");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]')?.getAttribute('aria-pressed')==='true' && document.querySelector('table tbody')?.textContent.includes('fixture.example')") == "true");
                await session.PointerAsync(".ctrls-bar button[aria-pressed]");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('.ctrls-bar button[aria-pressed]').getAttribute('aria-pressed')==='false' && localStorage.getItem('config/search-hidden-columns')==='false'") == "true");
                await session.RestorePilotSessionAfterPreferenceSaveAsync();
                await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('table tbody').textContent.includes('fixture.example')") == "true");
                Assert.Equal("false", session.Host.Preferences["config/search-hidden-columns"]);
                await SetConnectionSearchAsync("");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('table tbody').textContent.includes('fixture.example')") == "true");
            }

            if (!session.BaselineEvidence)
            {
                session.SetClientSize(1500, 1000);
                await session.UntilAsync(async () => await session.ScriptAsync("innerWidth>1400") == "true");
                await session.ScriptAsync("document.querySelector('table').closest('.overflow-auto').scrollTop=800; new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))");
                await session.PointerAsync(".ctrls-bar button[role=combobox]");
                await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('[role=listbox] [role=option]')") == "true");
                var stackMetrics = await session.RecordPilotAsync("connections-1500-source-popover", PilotStackMeasure, representative: true);
                using (var metrics = JsonDocument.Parse(stackMetrics))
                    Assert.True(metrics.RootElement.GetProperty("aboveHeader").GetBoolean(), stackMetrics);
                await session.PointerAsync(".ctrls-bar button[role=combobox]");
                await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('[role=listbox]')") == "true");

                // The adopted two-tab filter exposes a real keyboard menu and restores focus.
                Assert.Equal("2", await session.ScriptAsync("document.querySelectorAll('[role=tab]').length"));
                await session.PointerAsync("[role=tab][aria-haspopup=menu]");
                await session.PointerAsync("[role=tab][aria-haspopup=menu]");
                await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('[role=tab][aria-haspopup=menu]')?.getAttribute('aria-expanded')==='true' && document.querySelectorAll('[role=menuitemradio]').length===2") == "true");
                Assert.Equal("true", await session.ScriptAsync("document.activeElement?.getAttribute('role')==='menuitemradio'"));
                await session.UntilAsync(async () => await session.ScriptAsync("(() => {const e=document.querySelector('[role=menu]');return e && getComputedStyle(e).opacity==='1' && !e.className.includes('floating-menu-enter')})()") == "true");
                const string connectionMenuMeasure = "(() => {const e=document.querySelector('[role=menu]'),r=e.getBoundingClientRect(),p=document.elementFromPoint(r.left+r.width/2,r.top+r.height/2);return {text:e.textContent,opacity:getComputedStyle(e).opacity,reachable:e.contains(p),left:r.left,top:r.top,right:r.right,bottom:r.bottom};})()";
                var menuJson = await session.RecordPilotAsync("connections-all-filter-menu", connectionMenuMeasure, representative: true);
                using (var menu = JsonDocument.Parse(menuJson))
                    Assert.True(menu.RootElement.GetProperty("reachable").GetBoolean(), menuJson);
                await session.ScriptAsync("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true})); true");
                await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('[role=menu]') && document.activeElement?.getAttribute('aria-haspopup')==='menu'") == "true");
            }

            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    [Theory]
    [InlineData("zh-CN", "light")]
    [InlineData("en-US", "dark")]
    public async Task ProxiesOverlayAndTouchSwipeNavigationSettleCleanly(string language, string theme)
    {
        if ((!CoreLayoutFixture.FullComparison && language != "en-US") || CoreLayoutFixture.BaselineEvidence) return;
        var session = await fixture.GetSessionAsync(language, theme);
        await session.RunAsync(nameof(ProxiesOverlayAndTouchSwipeNavigationSettleCleanly), async () =>
        {
            await session.PreparePilotSessionAsync();
            session.SetClientSize(640, 1000);
            await session.ScriptAsync("location.hash='#/proxies'; true");
            await session.UntilAsync(async () => await session.ScriptAsync("innerWidth<700 && !!document.querySelector('.proxy-group-card') && !!document.querySelector('.tab-bar') && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
            Assert.Equal("true", await session.ScriptAsync("[...document.querySelectorAll('.tab-bar-item')].every(e=>e.getAttribute('aria-label') && e.getBoundingClientRect().width>0) && document.querySelector('.tab-bar-item[aria-current=page]')?.getAttribute('aria-label')!==null"));
            await session.ScriptAsync("(() => {const e=document.querySelector('[data-group-name]:has(> .proxy-group-card)'); e.focus(); e.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true})); return true;})()");
            await session.UntilAsync(async () => await session.ScriptAsync("document.querySelector('.proxy-group-card[role=dialog]')?.getAttribute('aria-modal')==='true' && document.querySelector('.proxy-group-card-content')?.style.opacity==='1'") == "true");
            Assert.Equal("true", await session.ScriptAsync("document.querySelector('.proxy-group-card[role=dialog]').contains(document.activeElement)"));
            await session.ScriptAsync("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Tab',shiftKey:true,bubbles:true})); true");
            Assert.Equal("true", await session.ScriptAsync("document.querySelector('.proxy-group-card[role=dialog]').contains(document.activeElement)"));
            const string overlayMeasure = "(() => {const e=document.querySelector('.proxy-group-card[role=dialog]'),r=e.getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,width:innerWidth,height:innerHeight,glass:e.classList.contains('overlay-glass'),focus:e.contains(document.activeElement)};})()";
            var overlayJson = await session.RecordPilotAsync("proxy-overlay-640", overlayMeasure, representative: true);
            using (var overlay = JsonDocument.Parse(overlayJson))
            {
                Assert.True(overlay.RootElement.GetProperty("glass").GetBoolean(), overlayJson);
                var viewportWidth = overlay.RootElement.GetProperty("width").GetDouble();
                var viewportHeight = overlay.RootElement.GetProperty("height").GetDouble();
                Assert.InRange(overlay.RootElement.GetProperty("left").GetDouble(), 0, viewportWidth);
                Assert.InRange(overlay.RootElement.GetProperty("right").GetDouble(), 0, viewportWidth);
                Assert.InRange(overlay.RootElement.GetProperty("top").GetDouble(), 0, viewportHeight);
                Assert.InRange(overlay.RootElement.GetProperty("bottom").GetDouble(), 0, viewportHeight);
            }

            session.SetClientSize(700, 800);
            await session.UntilAsync(async () => await session.ScriptAsync("innerWidth>680 && innerWidth<750 && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
            await session.RecordPilotAsync("proxy-overlay-resized", overlayMeasure, representative: true);
            await session.ScriptAsync("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true})); true");
            await session.UntilAsync(async () => await session.ScriptAsync("!document.querySelector('.proxy-group-card[role=dialog]') && document.activeElement?.hasAttribute('data-group-name')") == "true");

            // Exercise the real RouterView/Transition handoff along the page order
            // (proxies -> overview -> connections), then a second navigation.
            const string swipeLeft = """
                (() => {
                  const main=document.querySelector('.home-page main');
                  const touch=x=>new Touch({identifier:1,target:main,clientX:x,clientY:350});
                  const send=(name,x)=>main.dispatchEvent(new TouchEvent(name,{bubbles:true,cancelable:true,touches:name==='touchend'?[]:[touch(x)],changedTouches:[touch(x)]}));
                  send('touchstart',650); send('touchmove',620); send('touchmove',100); send('touchend',100);
                  return true;
                })()
                """;
            await session.ScriptAsync(swipeLeft);
            await session.UntilAsync(async () => await session.ScriptAsync("location.hash==='#/overview' && !document.querySelector('.home-page main > div').style.transform && !document.querySelector('.home-page main > div').style.getPropertyValue('--swipe-offset') && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
            await session.ScriptAsync(swipeLeft);
            await session.UntilAsync(async () => await session.ScriptAsync("location.hash==='#/connections' && document.querySelector('[role=tab]') && !document.querySelector('.home-page main > div').style.transform && !document.querySelector('.home-page main > div').style.getPropertyValue('--swipe-offset') && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
            await session.RecordPilotAsync("swipe-connections-settled", PilotTableMeasure, representative: true);
            await session.PointerAsync(".tab-bar-item:last-child");
            await session.UntilAsync(async () => await session.ScriptAsync("location.hash==='#/rules' && document.querySelector('table tbody')?.textContent.includes('pilot-two.example') && !document.querySelector('.home-page main > div').style.transform") == "true");

            Assert.Empty(session.Api.Errors);
            Assert.False(session.Host.IsRunning);
        });
    }

    private static void AssertConnectionDensity(string json, int expectedHeight)
    {
        using var measured = JsonDocument.Parse(json);
        var rows = measured.RootElement.GetProperty("rows").EnumerateArray().ToArray();
        Assert.True(rows.Length >= 2, json);
        double? previousBottom = null;
        foreach (var row in rows)
        {
            Assert.InRange(row.GetProperty("rect").GetProperty("height").GetDouble(), expectedHeight - 0.5, expectedHeight + 0.5);
            Assert.InRange(row.GetProperty("requestedHeight").GetDouble(), expectedHeight - 0.5, expectedHeight + 0.5);
            var top = row.GetProperty("rect").GetProperty("top").GetDouble();
            if (previousBottom.HasValue) Assert.InRange(top - previousBottom.Value, -0.5, 0.5);
            previousBottom = row.GetProperty("rect").GetProperty("bottom").GetDouble();
        }
    }

    private const string PilotTableMeasure = """
        (() => {
          const rect=e=>{const r=e.getBoundingClientRect(); return {left:r.left,top:r.top,right:r.right,bottom:r.bottom,width:r.width,height:r.height};};
          const table=document.querySelector('table');
          return {
            route:location.hash,viewport:{width:innerWidth,height:innerHeight},theme:document.documentElement.getAttribute('data-theme'),
            tableLayout:getComputedStyle(table).tableLayout,table:rect(table),
            scroll:rect(table.closest('.overflow-auto')),
            scrollState:{top:table.closest('.overflow-auto').scrollTop,height:table.closest('.overflow-auto').scrollHeight,clientHeight:table.closest('.overflow-auto').clientHeight},
            headers:[...table.querySelectorAll('th')].map(e=>({text:e.textContent.trim(),rect:rect(e)})),
            rows:[...table.querySelectorAll('tbody tr')].filter(r=>r.cells.length>1).map(r=>({rect:rect(r),requestedHeight:parseFloat(r.style.height),cells:[...r.cells].map(e=>({
              text:e.textContent.trim(),title:e.getAttribute('title'),rect:rect(e),clipped:e.scrollWidth>e.clientWidth,
              textAlign:getComputedStyle(e).textAlign
            }))})),
            tooltips:[...document.querySelectorAll('[role=tooltip]')].map(e=>({text:e.textContent,rect:rect(e),visible:getComputedStyle(e).visibility==='visible'}))
          };
        })()
        """;

    private const string PilotSearchMeasure = """
        (() => {
          const rect=e=>{const r=e.getBoundingClientRect(); return {left:r.left,top:r.top,right:r.right,bottom:r.bottom,width:r.width,height:r.height};};
          const input=document.querySelector('.ctrls-bar input[placeholder*="Regex"]'),label=input.closest('label'),wrapper=label.parentElement;
          const button=wrapper.querySelector('button[aria-pressed]'), errors=[];
          let funnel=null;
          if (!button) errors.push('Search wrapper has no scope funnel');
          else {
            const b=rect(button),w=rect(wrapper),i=rect(input),style=getComputedStyle(button);
            const hit=document.elementFromPoint(b.left+b.width/2,b.top+b.height/2);
            if (b.width<20 || b.height<20 || style.visibility!=='visible' || style.display==='none' || Number(style.opacity)===0) errors.push('Funnel is not visible');
            if (b.left<w.left-1 || b.right>w.right+1 || b.top<w.top-1 || b.bottom>w.bottom+1) errors.push('Funnel escapes search wrapper');
            if (b.left<0 || b.right>innerWidth || b.top<0 || b.bottom>innerHeight) errors.push('Funnel escapes viewport');
            if (b.right>i.left+1) errors.push('Funnel overlaps input text');
            if (!button.contains(hit)) errors.push('Funnel is covered at its click point');
            funnel={rect:b,label:button.getAttribute('aria-label'),pressed:button.getAttribute('aria-pressed'),hit:hit?.tagName};
          }
          return {route:location.hash,viewport:{width:innerWidth,height:innerHeight},errors,funnel,wrapper:rect(wrapper),input:rect(input),
            preference:localStorage.getItem('config/search-hidden-columns'),search:input.value,
            tableText:document.querySelector('table').textContent};
        })()
        """;

    private const string PilotStackMeasure = """
        (() => {
          const rect=e=>{const r=e.getBoundingClientRect(); return {left:r.left,top:r.top,right:r.right,bottom:r.bottom,width:r.width,height:r.height};};
          const header=document.querySelector('table thead'),panel=document.querySelector('[role=listbox]'),h=rect(header),p=rect(panel);
          const left=Math.max(h.left,p.left),right=Math.min(h.right,p.right),top=Math.max(h.top,p.top),bottom=Math.min(h.bottom,p.bottom);
          const hit=right>left && bottom>top ? document.elementFromPoint((left+right)/2,(top+bottom)/2) : null;
          return {route:location.hash,header:h,panel:p,headerZ:getComputedStyle(header).zIndex,panelZ:getComputedStyle(panel).zIndex,
            panelText:panel.textContent,hit:hit?.outerHTML,aboveHeader:!!hit && panel.contains(hit)};
        })()
        """;

    private const string Measure = """
        (() => {
          const errors = [], near = (a,b) => Math.abs(a-b) < 2;
          const rect = el => el.getBoundingClientRect();
          const content = document.querySelector('.core-content');
          const profile = content.querySelector('.core-layout > section');
          const output = document.querySelector('.core-output-panel');
          const backend = document.querySelector('#core-settings-backendSettings .core-layout > div');
          const profileCard = profile.querySelector('.settings-grid'), backendCard = backend.querySelector('.settings-grid');
          const toolbar = document.querySelector('.core-toolbar');
          const cr = rect(content), pr = rect(profileCard), br = rect(backendCard), tr = rect(toolbar), or = rect(output);
          const alignedBar=toolbar.closest('.ctrls-bar'),alignedContainer=alignedBar.parentElement,alignedRoot=alignedContainer.parentElement;
          if (parseFloat(getComputedStyle(alignedRoot).paddingTop)!==0 || !near(parseFloat(getComputedStyle(alignedContainer).paddingTop),12)) errors.push('page-aligned zero-inset toolbar padding');
          const contentWidth = content.clientWidth - parseFloat(getComputedStyle(content).paddingLeft) - parseFloat(getComputedStyle(content).paddingRight);
          const wide = contentWidth >= 1000;
          if (!near(tr.left, pr.left)) errors.push('toolbar/profile left edge');
          const lamp = toolbar.querySelector('.core-runtime-dot'), lr = rect(lamp), sr = rect(toolbar.querySelector('.core-status-box'));
          const precise = (a,b) => Math.abs(a-b) < 0.5;
          // Retained visual contract; v2 density and actual-content breakpoints are also accepted.
          if (!precise(sr.height, 36)) errors.push('visual contract: status box height 36px');
          if (!precise(lr.left - pr.left, 2) || !precise(sr.left - pr.left, 30)) errors.push('retained lamp/status optical insets');
          if (!precise(lr.width, 12) || !precise(lr.height, 12) || !precise(sr.left - lr.right, 16)) errors.push('lamp diameter/status gap');
          if (!precise(lr.top + lr.height/2, sr.top + sr.height/2)) errors.push('lamp/status vertical center');
          const originalClass = lamp.className, reference = document.createElement('span');
          toolbar.appendChild(reference);
          try {
            for (const state of ['bg-success', 'bg-warning']) {
              lamp.className = 'core-runtime-dot ' + state;
              const style = getComputedStyle(lamp);
              reference.style.boxShadow = `0 0 0 4px color-mix(in srgb, ${style.backgroundColor} 30%, transparent)`;
              if (style.boxShadow !== getComputedStyle(reference).boxShadow) errors.push(state + ' lamp glow');
            }
          } finally { lamp.className = originalClass; reference.remove(); }
          const save = document.querySelector('[data-testid=save-core-profile]');
          const secret = document.querySelector('#core-secret');
          if (!near(rect(save).top,rect(secret).top) || !near(rect(save).left - rect(secret).right, 8)) errors.push('save/secret inline');
          if (profile.querySelector('h2').textContent.includes('·')) errors.push('duplicate core name in heading');
          if (!near(pr.left, br.left) || !near(pr.width, br.width)) errors.push('profile/backend columns');
          const optionTitle = profileCard.nextElementSibling, optionRow = profile.querySelector('.setting-item');
          if (!precise(rect(optionTitle).top - pr.bottom, 16)) errors.push('profile/options title gap');
          if (contentWidth >= 640) {
            for (const row of profileCard.querySelectorAll('.core-profile-row'))
              if (Math.abs(rect(row).height - rect(optionRow).height) > 1) errors.push('profile/options row height');
          }
          const actions = [...toolbar.querySelectorAll('.core-runtime-actions button')];
          if (toolbar.querySelector('select') || actions.length !== 3) errors.push('runtime toolbar must only have switch/start/stop');
          for (const [index, action] of actions.entries()) {
            const ar = rect(action);
            if (!precise(ar.width, 72) || !precise(ar.height, 34)) errors.push('visual contract: Core action 72x34px');
            if (index && !precise(ar.left - rect(actions[index-1]).right, 8)) errors.push('visual contract: Core action gap 8px');
          }
          if (wide && !near(tr.right, pr.right)) errors.push('toolbar/profile right edge');
          if (wide && (!near(pr.top, or.top) || !near(or.bottom, rect(profile).bottom))) errors.push('output does not align with left column');
          if (!wide && or.top < rect(profile).bottom) errors.push('narrow layout did not stack');
          for (const id of ['core-exe','core-config','core-api','core-secret']) {
            const input = document.getElementById(id), label = document.querySelector(`label[for="${id}"]`);
            const ir = rect(input), lr = rect(label);
            if (!precise(ir.height, 32)) errors.push('visual contract: field input height 32px');
            if (contentWidth >= 640 && (lr.right > ir.left || !near(lr.top+lr.height/2,ir.top+ir.height/2))) errors.push(id + ' label/input row');
            if (contentWidth < 640 && lr.bottom > ir.top) errors.push(id + ' narrow field');
            if (ir.width < 60 || ir.right > pr.right || ir.left < pr.left) errors.push(id + ' clipped input');
          }
          const style = getComputedStyle(output);
          if (style.backgroundColor === 'rgba(0, 0, 0, 0)' || parseFloat(style.borderTopLeftRadius) === 0) errors.push('output card surface');
          const windows = document.querySelector('[aria-label="最小化"]');
          if (windows && tr.right > rect(windows).left) errors.push('toolbar overlaps window controls');
          if (content.parentElement.scrollWidth > content.parentElement.clientWidth) errors.push('page horizontal overflow');
          return {errors, viewportWidth:innerWidth, contentWidth, wide, pathInset:rect(document.getElementById('core-exe')).left-pr.left, pathInputWidth:rect(document.getElementById('core-exe')).width, statusHeight:sr.height, actionSizes:actions.map(a=>({width:rect(a).width,height:rect(a).height})), toolbarLeft:tr.left, profileLeft:pr.left, backendLeft:br.left, profileWidth:pr.width, backendWidth:br.width, outputHeight:or.height, lampInset:lr.left-pr.left, statusInset:sr.left-pr.left, lampGap:sr.left-lr.right, lampCenterOffset:lr.top+lr.height/2-sr.top-sr.height/2};
        })()
        """;
}

public sealed class CoreLayoutFixture : IAsyncLifetime, IAsyncDisposable
{
    internal static bool BaselineEvidence => Environment.GetEnvironmentVariable("DASHBOARD_UPSTREAM_UI_BASELINE") == "1";
    internal static bool FullComparison => BaselineEvidence || Environment.GetEnvironmentVariable("DASHBOARD_UI_VISUAL_COMPARISON") == "1";

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<(string Language, string Theme), CoreLayoutSession> _sessions = [];
    private bool _disposed;

    public Task InitializeAsync() => Task.CompletedTask;

    internal async Task<CoreLayoutSession> GetSessionAsync(string language, string theme)
    {
        await _gate.WaitAsync();
        try
        {
            if (!_sessions.TryGetValue((language, theme), out var session))
            {
                session = await CoreLayoutSession.StartAsync(language, theme);
                _sessions.Add((language, theme), session);
            }
            return session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        List<Exception>? errors = null;
        foreach (var session in _sessions.Values)
        {
            try { await session.DisposeAsync(); }
            catch (Exception error) { (errors ??= []).Add(error); }
        }
        _sessions.Clear();
        _gate.Dispose();
        if (errors is not null) throw new AggregateException(errors);
    }

    async ValueTask IAsyncDisposable.DisposeAsync() => await DisposeAsync();
}

internal sealed class CoreLayoutSession : IAsyncDisposable
{
    private readonly TestDirectory _directory;
    private readonly Thread _thread;
    private readonly SemaphoreSlim _executionLock = new(1, 1);
    private DashboardHost _host = null!;
    private MainForm _form = null!;
    private long _epoch = 100;
    private bool _pilotPrepared;
    private bool _disposed;

    public string Language { get; }
    public string Theme { get; }
    public bool BaselineEvidence { get; }
    public bool FullComparison { get; }
    public SyntheticClashApi Api { get; }
    public DashboardHost Host => _host;

    private CoreLayoutSession(string language, string theme, bool baselineEvidence, bool fullComparison, TestDirectory directory, SyntheticClashApi api, Thread thread)
    {
        Language = language;
        Theme = theme;
        BaselineEvidence = baselineEvidence;
        FullComparison = fullComparison;
        _directory = directory;
        Api = api;
        _thread = thread;
    }

    public static async Task<CoreLayoutSession> StartAsync(string language, string theme)
    {
        // Comparison capture reuses this host; the default run keeps representative evidence.
        var dashboardDirectory = Environment.GetEnvironmentVariable("DASHBOARD_UPSTREAM_UI_RESOURCES")
            ?? Path.Combine(TestDirectory.RepositoryRoot, "resources", "dashboard");
        var baselineEvidence = Environment.GetEnvironmentVariable("DASHBOARD_UPSTREAM_UI_BASELINE") == "1";
        var fullComparison = baselineEvidence || Environment.GetEnvironmentVariable("DASHBOARD_UI_VISUAL_COMPARISON") == "1";
        var directory = new TestDirectory($"CoreLayout-{language}");
        var root = directory.Path;
        Directory.CreateDirectory(root);
        var initial = new SettingsStore(root);
        var api = new SyntheticClashApi
        {
            Rows = 1,
            RulesResponse = new
            {
                rules = new[]
                {
                    new
                    {
                        type = "Domain",
                        payload = "pilot-two.example",
                        proxy = "Group-0",
                        size = 1,
                        extra = new { disabled = false, hitCount = 2, missCount = 10, hitAt = "2025-01-02T03:04:05", missAt = "2025-02-03T04:05:06" }
                    },
                    new
                    {
                        type = "DomainSuffix",
                        payload = "pilot-ten.example",
                        proxy = "Group-1",
                        size = 10,
                        extra = new { disabled = false, hitCount = 10, missCount = 2, hitAt = "2025-01-02T03:04:05", missAt = "2025-02-03T04:05:06" }
                    },
                    new
                    {
                        type = "DomainKeyword",
                        payload = "pilot-large.example",
                        proxy = "Group-2",
                        size = 12345,
                        extra = new { disabled = false, hitCount = 1234567, missCount = 987654, hitAt = "2025-01-02T03:04:05", missAt = "2025-02-03T04:05:06" }
                    },
                    new
                    {
                        type = "Match",
                        payload = "",
                        proxy = "DIRECT",
                        size = 0,
                        extra = new { disabled = false, hitCount = 0, missCount = 0, hitAt = "", missAt = "" }
                    }
                }
            },
            LogResponse = tick => new
            {
                type = tick % 3 == 0 ? "error" : tick % 3 == 1 ? "info" : "warning",
                payload = tick % 3 == 0 ? "pilot-log failed to resolve upstream.example: isolated fixture timeout"
                    : tick % 3 == 1 ? "pilot-log [TCP] 192.0.2.1:10000 --> fixture.example:443 match DomainSuffix(example) using Group-0[Node-0]"
                    : "pilot-log long payload " + string.Concat(Enumerable.Repeat("upstream.example:443 / fixture-only-routing-detail / ", 12))
            }
        };
        try
        {
            foreach (var kind in Enum.GetValues<CoreKind>())
            {
                var profile = initial.Current.Profile(kind);
                await initial.UpdateProfileAsync(kind, profile.Revision, new()
                {
                    ExePath = profile.ExePath,
                    ConfigPath = profile.ConfigPath,
                    ApiUrl = api.Origin
                });
            }
            await initial.SavePreferencesAsync(new Dictionary<string, string>
            {
                ["config/language"] = language,
                ["config/default-theme"] = theme,
                ["config/auto-theme"] = "false",
                ["config/is-sidebar-collapsed"] = "true",
                ["config/auto-ip-check"] = "false",
                ["config/auto-connection-check"] = "false",
                ["config/check-upgrade-core"] = "false"
            });
            await initial.CompleteSetupAsync();

            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            CoreLayoutSession? session = null;
            var thread = new Thread(() =>
            {
                using var host = new DashboardHost(root, dashboardDirectory, ephemeralPort: true, () => false);
                using var form = new MainForm(host, WebViewDataMaintenance.PlanForCurrentContent(root, dashboardDirectory: dashboardDirectory));
                form.ShowInTaskbar = false;
                // Below the production desktop minimum, exercise the same UI's narrow
                // layout in this isolated window; do not change the product minimum.
                form.MinimumSize = new System.Drawing.Size(640, 480);
                form.StartPosition = FormStartPosition.Manual;
                form.Location = new System.Drawing.Point(-15000, -15000);
                session!._host = host;
                session._form = form;
                form.Shown += async (_, _) =>
                {
                    try
                    {
                        await session.UntilAsync(async () => await session.ScriptAsync("!!document.querySelector('#core-exe')") == "true");
                        ready.TrySetResult();
                    }
                    catch (Exception error)
                    {
                        try { await host.ShutdownAsync(); await TestBrowser.DisposeAsync(form); }
                        catch { }
                        finally { form.CloseForApplicationExit(); }
                        ready.TrySetException(error);
                    }
                };
                Application.Run(form);
            })
            { IsBackground = true };
            session = new CoreLayoutSession(language, theme, baselineEvidence, fullComparison, directory, api, thread);
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(40));
            return session;
        }
        catch
        {
            await api.DisposeAsync();
            await directory.DisposeAsync();
            throw;
        }
    }

    public async Task RunAsync(string testName, Func<Task> action)
    {
        await _executionLock.WaitAsync();
        try
        {
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _form.BeginInvoke(new Action(async () =>
            {
                try
                {
                    await action();
                    completion.TrySetResult();
                }
                catch (Exception error)
                {
                    try
                    {
                        var failureDirectory = TestDirectory.ReportDirectory("core-layout");
                        await File.WriteAllTextAsync(Path.Combine(failureDirectory, $"failure-{Language}-{testName}.txt"), error.ToString());
                        if (View()?.CoreWebView2 is not null)
                            await CaptureScreenshotAsync(Path.Combine(failureDirectory, $"failure-{Language}-{testName}.png"), representative: true);
                    }
                    catch { /* Keep the test failure if WebView diagnostics are unavailable. */ }
                    completion.TrySetException(error);
                }
            }));
            await completion.Task.WaitAsync(TimeSpan.FromSeconds(120));
        }
        finally
        {
            _executionLock.Release();
        }
    }

    public WebView2? View() => _form.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<WebView2>()).SingleOrDefault();

    public async Task<string> ScriptAsync(string code) => View()?.CoreWebView2 is { } core ? await core.ExecuteScriptAsync(code) : "null";

    public void PostWebMessage(string json) => View()!.CoreWebView2.PostWebMessageAsJson(json);

    public void SetClientSize(int width, int height) => _form.ClientSize = new System.Drawing.Size(width, height);

    public void SetFormSize(int width, int height) => _form.Size = new System.Drawing.Size(width, height);

    public async Task CaptureScreenshotAsync(string path, bool representative = false)
    {
        if (!FullComparison && !representative) return;
        await using var image = File.Create(path);
        await View()!.CoreWebView2.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, image);
    }

    public async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (!await condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                var failureDirectory = TestDirectory.ReportDirectory("core-layout");
                await File.WriteAllTextAsync(Path.Combine(failureDirectory, $"failure-{Language}.json"), await ScriptAsync("JSON.stringify({route:location.hash,downloads:document.querySelector('#core-settings-backendSettings .grid-rows-4')?.outerHTML,titles:[...document.querySelectorAll('.ctrls-bar [title]')].map(e=>({tag:e.tagName,title:e.title})),controls:[...document.querySelectorAll('.ctrls-bar [role=combobox]')].map(e=>e.textContent),animations:document.getAnimations().map(a=>({state:a.playState,iterations:a.effect?.getComputedTiming().iterations,target:a.effect?.target?.className}))})"));
                throw new TimeoutException("Core layout did not settle; see failure-* layout evidence.");
            }
            await Task.Delay(50);
        }
    }

    public void SendStoppedOrRunningRuntime(bool isRunning, int? processId)
    {
        var runtime = _host.BuildRuntimeState(false) with
        {
            IsRunning = isRunning,
            ProcessId = processId,
            RuntimeEpoch = _epoch++
        };
        PostWebMessage(HostBridgeJson.Serialize(HostOutboundMessage.Runtime(runtime)));
    }

    public void SendStateWithProfiles(Dictionary<string, CoreProfileState> profiles)
    {
        var original = _host.BuildState(false);
        var runtime = original.Runtime with { RuntimeEpoch = _epoch++ };
        PostWebMessage(HostBridgeJson.Serialize(new { protocolVersion = 2, type = "state", state = original with { Profiles = profiles, Runtime = runtime } }));
    }

    public void SendBackendState(bool? readOnlyTun = null, string apiStatus = "ready")
    {
        var state = _host.BuildState(false);
        var kind = readOnlyTun.HasValue ? CoreKind.SingBox : CoreKind.Mihomo;
        var runtime = state.Runtime with
        {
            CoreType = kind,
            CoreTitle = AppSettings.CoreTitleFor(kind),
            IsRunning = true,
            ProcessId = 12345,
            ApiStatus = apiStatus,
            RuntimeEpoch = _epoch++,
            ApiUrl = Api.Origin,
            ReadOnlyTunEnabled = readOnlyTun
        };
        PostWebMessage(HostBridgeJson.Serialize(new { protocolVersion = 2, type = "state", state = state with { Runtime = runtime } }));
    }

    public async Task NavigateToCoreStoppedAsync()
    {
        _pilotPrepared = false;
        Api.ConfigStatusCode = 200;
        Api.ConfigResponse = null;
        Api.ConnectionsResponse = null;
        Api.Rows = 1;
        // Close any lingering modals and reset to a clean stopped Core page.
        await ScriptAsync("""
            (() => {
              document.querySelector('[data-testid=reload-draft-confirmation] button')?.click();
              const dialog = document.querySelector('[data-testid=switch-core-dialog]');
              if (dialog?.open) dialog.querySelector('.modal-action .dashboard-action-btn')?.click();
              document.querySelector('.modal-open button[aria-label=close]')?.click();
              location.hash = '#/core';
              return true;
            })()
            """);
        var stopped = _host.BuildState(false);
        PostWebMessage(HostBridgeJson.Serialize(new { protocolVersion = 2, type = "state", state = stopped with { Runtime = stopped.Runtime with { RuntimeEpoch = _epoch++ } } }));
        await UntilAsync(async () => await ScriptAsync("location.hash.startsWith('#/core') && !!document.querySelector('#core-exe') && !document.querySelector('[data-testid=switch-core-dialog]') && !document.querySelector('.core-status-pid')") == "true");
    }

    public async Task PreparePilotSessionAsync(bool forceReload = false)
    {
        Api.ConfigStatusCode = 200;
        Api.ConfigResponse = null;
        Api.ConnectionsResponse = null;
        Api.Rows = 1;
        if (!_pilotPrepared || forceReload)
        {
            // Earlier cases leave unsaved drafts or route state; reload so the host can acknowledge preference saves
            // and Overview mounts without first populating rules on /rules.
            await ScriptAsync("location.hash='#/core'; window.__pilotReloadPending=true; true");
            View()!.CoreWebView2.Reload();
            await UntilAsync(async () => await ScriptAsync("!window.__pilotReloadPending && !!document.querySelector('#core-exe')") == "true");
            await View()!.CoreWebView2.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}");
            _pilotPrepared = true;
        }
        else
        {
            await ScriptAsync("""
                (() => {
                  document.querySelector('.modal-open button[aria-label=close]')?.click();
                  location.hash = '#/core';
                  return true;
                })()
                """);
            await UntilAsync(async () => await ScriptAsync("location.hash.startsWith('#/core') && !!document.querySelector('#core-exe') && !document.querySelector('.modal-open')") == "true");
        }
        await ScriptAsync("""
            (() => {
              for (const [key,value] of Object.entries({
                'config/is-sidebar-collapsed':'true',
                'config/connection-display-style':'table',
                'config/connection-table-columns':'["host","type"]',
                'config/search-hidden-columns':'false',
                'config/rule-display-style':'table',
                'config/log-display-style':'table',
                'config/logs-table-sorting':'[]',
                'config/rules-table-sorting':'[]',
                'config/overview-card-order':'[{"card":"RuleHitCountCard","visible":true}]'
              })) {
                const oldValue=localStorage.getItem(key);
                localStorage.setItem(key,value);
                window.dispatchEvent(new StorageEvent('storage',{key,oldValue,newValue:value,storageArea:localStorage}));
              }
              return true;
            })()
            """);
        await RestorePilotSessionAfterPreferenceSaveAsync();
        await UntilAsync(async () => await ScriptAsync("document.querySelectorAll('#core-settings-backendSettings input[type=checkbox]').length===2") == "true");
    }

    public async Task RestorePilotSessionAfterPreferenceSaveAsync()
    {
        // Settings events and replies carry the stopped host runtime; restore only after acknowledgement.
        Assert.True(await _form.FlushPreferencesAsync());
        SendBackendState();
    }

    public async Task<string> RecordPilotAsync(string name, string measurement, bool representative = false)
    {
        var pilotEvidence = Path.Combine(TestDirectory.ReportDirectory("upstream-ui"), BaselineEvidence ? "d0" : "d1");
        Directory.CreateDirectory(pilotEvidence);
        await UntilAsync(async () => await ScriptAsync("!document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity)") == "true");
        var json = await ScriptAsync(measurement);
        var file = Path.Combine(pilotEvidence, $"{Language}-{Theme}-{name}");
        await File.WriteAllTextAsync(file + ".json", json);
        await CaptureScreenshotAsync(file + ".png", representative);
        return json;
    }

    public async Task PointerAsync(string selector, bool click = true)
    {
        await UntilAsync(async () => await ScriptAsync($$"""
            (() => { const e=document.querySelector({{JsonSerializer.Serialize(selector)}}); if (!e) return false;
              const r=e.getBoundingClientRect();
              return r.width>0 && r.height>0 && e.contains(document.elementFromPoint(r.left+r.width/2,r.top+r.height/2))
                && !document.getAnimations().some(a=>a.playState==='running' && a.effect?.getComputedTiming().iterations!==Infinity); })()
            """) == "true");
        using var point = JsonDocument.Parse(await ScriptAsync($$"""
            (() => { const e=document.querySelector({{JsonSerializer.Serialize(selector)}}), r=e.getBoundingClientRect();
              const x=r.left+r.width/2,y=r.top+r.height/2;
              return {x,y,reachable:e.contains(document.elementFromPoint(x,y))}; })()
            """));
        Assert.True(point.RootElement.GetProperty("reachable").GetBoolean(), point.RootElement.ToString());
        var x = point.RootElement.GetProperty("x").GetDouble();
        var y = point.RootElement.GetProperty("y").GetDouble();
        await View()!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x, y }));
        if (!click) return;
        foreach (var type in new[] { "mousePressed", "mouseReleased" })
            await View()!.CoreWebView2.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 }));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_thread.IsAlive && _form is not null && !_form.IsDisposed)
            {
                var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _form.BeginInvoke(new Action(async () =>
                {
                    try
                    {
                        await _host.ShutdownAsync();
                        await TestBrowser.DisposeAsync(_form);
                        closed.TrySetResult();
                    }
                    catch (Exception error)
                    {
                        closed.TrySetException(error);
                    }
                    finally
                    {
                        _form.CloseForApplicationExit();
                    }
                }));
                await closed.Task.WaitAsync(TimeSpan.FromSeconds(30));
            }
        }
        finally
        {
            Assert.True(_thread.Join(TimeSpan.FromSeconds(30)));
            await Api.DisposeAsync();
            await _directory.DisposeAsync();
            _executionLock.Dispose();
        }
    }
}
