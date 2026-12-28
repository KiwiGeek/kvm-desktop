using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using JetKVM.Desktop.Core;
using JetKVM.Desktop.Native;
using Wpf.Ui.Controls;
using Button = Wpf.Ui.Controls.Button;
using PasswordBox = Wpf.Ui.Controls.PasswordBox;
using TextBlock = Wpf.Ui.Controls.TextBlock;
using TextBox = Wpf.Ui.Controls.TextBox;

namespace JetKVM.Desktop.Views;

/// <summary>
/// Device settings for the native session. Calls use the session already open, so this window
/// does not start a second WebRTC connection. Passwords and other secrets are not logged.
/// </summary>
public partial class DeviceSettingsWindow : FluentWindow
{
    private static readonly string[] Sections =
    [
        "General", "Network", "Video", "Keyboard", "Hardware", "Access",
        "Cloud", "Remote access", "MQTT", "Advanced", "OS Services",
    ];

    private readonly NativeJetKvmSession _session;
    private readonly Device _device;
    private readonly Action<string?>? _passwordChanged;
    private readonly CancellationTokenSource _cts = new();
    private bool _loading;
    private JsonObject? _networkSettings;

    internal DeviceSettingsWindow(NativeJetKvmSession session, Device device, Action<string?>? passwordChanged = null)
    {
        _session = session;
        _device = device;
        _passwordChanged = passwordChanged;
        InitializeComponent();
        SectionList.ItemsSource = Sections;
        Loaded += (_, _) => SectionList.SelectedIndex = 0;
        Closed += (_, _) => _cts.Cancel();
    }

    private async void OnSectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SectionList.SelectedItem is not string section) return;
        await ShowSectionAsync(section);
    }

    private async Task ShowSectionAsync(string section, bool force = false)
    {
        if (_loading && !force) return;
        _loading = true;
        SectionTitle.Text = section;
        StatusText.Text = "Loading…";
        ErrorText.Text = "";
        SectionBody.Children.Clear();
        try
        {
            switch (section)
            {
                case "General": await LoadGeneralAsync(); break;
                case "Network": await LoadNetworkAsync(); break;
                case "Video": await LoadVideoAsync(); break;
                case "Keyboard": await LoadKeyboardAsync(); break;
                case "Hardware": await LoadHardwareAsync(); break;
                case "Access": await LoadAccessAsync(); break;
                case "Cloud": await LoadCloudAsync(); break;
                case "Remote access": await LoadRemoteAsync(); break;
                case "MQTT": await LoadMqttAsync(); break;
                case "Advanced": await LoadAdvancedAsync(); break;
                case "OS Services": LoadOsServices(); break;
            }
            if (StatusText.Text == "Loading…") StatusText.Text = "These settings live on the JetKVM.";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            StatusText.Text = "Couldn't load this page.";
        }
        finally
        {
            _loading = false;
        }
    }

    private async Task LoadGeneralAsync()
    {
        var version = await _session.TryCallDeviceAsync("getLocalVersion", ct: _cts.Token);
        AddNote(version.ValueKind != JsonValueKind.Undefined ? DeviceSettingsJson.VersionSummary(version) : "The device did not report a version.");

        var auto = await _session.TryCallDeviceAsync("getAutoUpdateState", ct: _cts.Token);
        if (auto.ValueKind != JsonValueKind.Undefined)
            AddToggle("Install updates automatically", DeviceSettingsJson.BoolResult(auto), async on =>
            {
                await _session.CallDeviceAsync("setAutoUpdateState", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "Automatic updates are on." : "Automatic updates are off.";
            });

        var channel = await _session.TryCallDeviceAsync("getDevChannelState", ct: _cts.Token);
        if (channel.ValueKind != JsonValueKind.Undefined)
            AddToggle("Use the development update channel", DeviceSettingsJson.BoolResult(channel), async on =>
            {
                await _session.CallDeviceAsync("setDevChannelState", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "Development updates are on." : "Development updates are off.";
            });

        var updateText = AddNote("Check for a firmware update before installing one.");
        AddButtons(
            ("Check for updates", async () =>
            {
                var status = await _session.CallDeviceAsync("getUpdateStatus", timeout: TimeSpan.FromSeconds(20), ct: _cts.Token);
                var offer = DeviceSettingsJson.ParseUpdate(status);
                updateText.Text = offer.Describe();
                StatusText.Text = offer.Available ? "An update is available." : "Update check finished.";
            }),
            ("Install update", async () =>
            {
                if (!Confirm("Install the available update? The JetKVM will reboot and this session will drop.")) return;
                await _session.CallDeviceAsync("tryUpdate", timeout: TimeSpan.FromSeconds(20), ct: _cts.Token);
                StatusText.Text = "The JetKVM is installing the update.";
            }),
            ("Reboot", async () =>
            {
                if (!Confirm("Reboot this JetKVM? The session will drop until it comes back.")) return;
                await _session.CallDeviceAsync("reboot", new { force = true }, ct: _cts.Token);
                StatusText.Text = "The JetKVM is rebooting.";
            }));
    }

    private async Task LoadNetworkAsync()
    {
        var settingsEl = await _session.CallDeviceAsync("getNetworkSettings", ct: _cts.Token);
        var state = await _session.TryCallDeviceAsync("getNetworkState", ct: _cts.Token);
        _networkSettings = DeviceSettingsJson.NetworkSettingsObject(settingsEl);
        AddNote(state.ValueKind == JsonValueKind.Object ? DeviceSettingsJson.NetworkSummary(state) : "Network state unavailable.");

        var hostname = AddField("Hostname", NodeText(_networkSettings, "hostname"));
        var domain = AddField("Domain", NodeText(_networkSettings, "domain"));
        var ipv4Mode = AddChoice("IPv4", NodeText(_networkSettings, "ipv4_mode"), "dhcp", "static", "disabled");
        var static4 = _networkSettings["ipv4_static"] as JsonObject;
        var address = AddField("IPv4 address", NodeText(static4, "address"));
        var netmask = AddField("IPv4 netmask", NodeText(static4, "netmask"));
        var gateway = AddField("IPv4 gateway", NodeText(static4, "gateway"));
        var dns = AddField("IPv4 DNS", static4 == null ? "" : string.Join(", ", (static4["dns"] as JsonArray)?.Select(n => n?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)) ?? []));
        var ipv6Mode = AddChoice("IPv6", NodeText(_networkSettings, "ipv6_mode"), "slaac", "static", "link_local", "disabled");
        var mdns = AddChoice("mDNS", NodeText(_networkSettings, "mdns_mode"), "auto", "ipv4_only", "ipv6_only", "disabled");
        var timeSync = AddChoice("Time sync", NodeText(_networkSettings, "time_sync_mode"), "ntp_only", "ntp_and_http", "http_only", "custom");
        var proxy = AddField("HTTP proxy", NodeText(_networkSettings, "http_proxy"));

        AddButtons(
            ("Save network settings", async () =>
            {
                var next = DeviceSettingsJson.NetworkSettingsObject(JsonSerializer.SerializeToElement(_networkSettings));
                next["hostname"] = hostname.Text.Trim();
                next["domain"] = domain.Text.Trim();
                next["ipv4_mode"] = Choice(ipv4Mode);
                next["ipv6_mode"] = Choice(ipv6Mode);
                next["mdns_mode"] = Choice(mdns);
                next["time_sync_mode"] = Choice(timeSync);
                next["http_proxy"] = proxy.Text.Trim();
                var ipv4 = next["ipv4_static"] as JsonObject ?? new JsonObject();
                ipv4["address"] = address.Text.Trim();
                ipv4["netmask"] = netmask.Text.Trim();
                ipv4["gateway"] = gateway.Text.Trim();
                ipv4["dns"] = new JsonArray(DeviceSettingsJson.SplitList(dns.Text).Select(item => JsonValue.Create(item)).ToArray());
                next["ipv4_static"] = ipv4;
                if (NetworkNeedsConfirm(_networkSettings, next)
                    && !Confirm("Saving these network settings can reboot the JetKVM and change the address this session uses. Continue?"))
                    return;
                await _session.CallDeviceAsync("setNetworkSettings", new Dictionary<string, object?> { ["settings"] = JsonSerializer.SerializeToElement(next) }, ct: _cts.Token);
                StatusText.Text = "Network settings saved.";
                await ShowSectionAsync("Network", force: true);
            }),
            ("Renew DHCP lease", async () =>
            {
                if (!Confirm("Renew the DHCP lease? The JetKVM may get a new address.")) return;
                await _session.CallDeviceAsync("renewDHCPLease", ct: _cts.Token);
                StatusText.Text = "DHCP lease renewal requested.";
            }));
    }

    private async Task LoadVideoAsync()
    {
        var quality = await _session.CallDeviceAsync("getStreamQualityFactor", ct: _cts.Token);
        var qualityValue = DeviceSettingsJson.StringResult(quality);
        if (quality.ValueKind == JsonValueKind.Number) qualityValue = quality.GetDouble().ToString(System.Globalization.CultureInfo.InvariantCulture);
        var qualityBox = AddChoice("Stream quality", NormalizeQuality(qualityValue), ("1", "High"), ("0.5", "Medium"), ("0.1", "Low"));
        qualityBox.SelectionChanged += async (_, _) =>
        {
            if (_loading || qualityBox.SelectedItem is not ChoiceItem item) return;
            try
            {
                await _session.CallDeviceAsync("setStreamQualityFactor", new { factor = double.Parse(item.Value, System.Globalization.CultureInfo.InvariantCulture) }, ct: _cts.Token);
                StatusText.Text = "Stream quality set to " + item.Label + ".";
            }
            catch (Exception ex) { ShowError(ex.Message); }
        };

        var codec = DeviceSettingsJson.StringResult(await _session.CallDeviceAsync("getVideoCodecPreference", ct: _cts.Token));
        var codecBox = AddChoice("Video codec", string.IsNullOrEmpty(codec) ? "auto" : codec, ("auto", "Auto"), ("h265", "H.265"), ("h264", "H.264"));
        codecBox.SelectionChanged += async (_, _) =>
        {
            if (_loading || codecBox.SelectedItem is not ChoiceItem item) return;
            try
            {
                await _session.CallDeviceAsync("setVideoCodecPreference", new { codec = item.Value }, ct: _cts.Token);
                StatusText.Text = "Codec preference saved. Reconnect the session to renegotiate video.";
            }
            catch (Exception ex) { ShowError(ex.Message); }
        };

        var presets = DeviceSettingsJson.EdidPresets(await _session.CallDeviceAsync("getEDIDPresets", ct: _cts.Token));
        var currentEdid = DeviceSettingsJson.StringResult(await _session.CallDeviceAsync("getEDID", ct: _cts.Token));
        var match = presets.FirstOrDefault(p => string.Equals(p.Edid, currentEdid, StringComparison.OrdinalIgnoreCase));
        var edidChoices = presets.Select(p => (p.Edid, p.Name)).Append(("custom", "Custom")).ToArray();
        var edidBox = AddChoice("EDID", match.Edid ?? "custom", edidChoices);
        var custom = AddField("Custom EDID", match.Edid == null ? currentEdid : "");
        AddButtons(("Apply EDID", async () =>
        {
            var edid = Choice(edidBox) == "custom" ? custom.Text.Trim() : Choice(edidBox);
            if (edid.Length == 0) throw new InvalidOperationException("Enter an EDID.");
            await _session.CallDeviceAsync("setEDID", new { edid }, ct: _cts.Token);
            StatusText.Text = "EDID saved. The target may renegotiate the display.";
        }));

        var idle = await _session.TryCallDeviceAsync("getHostDisplayIdleMode", ct: _cts.Token);
        if (idle.ValueKind != JsonValueKind.Undefined)
            AddToggle("Turn the host display off when idle", DeviceSettingsJson.Flag(idle, "enabled") || DeviceSettingsJson.BoolResult(idle), async on =>
            {
                await _session.CallDeviceAsync("setHostDisplayIdleMode", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "The host display turns off when idle." : "The host display stays on.";
            });
    }

    private async Task LoadKeyboardAsync()
    {
        var layouts = DeviceSettingsJson.KeyboardLayouts(await _session.CallDeviceAsync("getKeyboardLayouts", ct: _cts.Token));
        var current = await _session.TryCallDeviceAsync("getKeyboardLayout", ct: _cts.Token);
        var data = current.ValueKind == JsonValueKind.Undefined
            ? await _session.TryCallDeviceAsync("getKeyboardLayoutData", ct: _cts.Token)
            : default;
        var selected = DeviceSettingsJson.CurrentKeyboardLayout(current, data.ValueKind == JsonValueKind.Undefined ? null : data);
        var choices = layouts.Select(l => (l.Id, l.Name)).ToArray();
        if (choices.Length == 0) choices = [(selected.Length == 0 ? "en-US" : selected, selected.Length == 0 ? "en-US" : selected)];
        var box = AddChoice("Keyboard layout", selected, choices);
        box.SelectionChanged += async (_, _) =>
        {
            if (_loading || box.SelectedItem is not ChoiceItem item) return;
            try
            {
                await _session.CallDeviceAsync("setKeyboardLayout", new { layout = item.Value }, ct: _cts.Token);
                StatusText.Text = "Keyboard layout set to " + item.Label + ".";
            }
            catch (Exception ex) { ShowError(ex.Message); }
        };

        var target = await _session.TryCallDeviceAsync("getKeyboardTargetSystem", ct: _cts.Token);
        if (target.ValueKind != JsonValueKind.Undefined)
        {
            var value = DeviceSettingsJson.StringResult(target);
            var targetBox = AddChoice("Target system", value, "windows", "macos", "linux");
            targetBox.SelectionChanged += async (_, _) =>
            {
                if (_loading || targetBox.SelectedItem is not ChoiceItem item) return;
                try
                {
                    await _session.CallDeviceAsync("setKeyboardTargetSystem", new { system = item.Value }, ct: _cts.Token);
                    StatusText.Text = "Target system set to " + item.Label + ".";
                }
                catch (Exception ex) { ShowError(ex.Message); }
            };
        }
    }

    private async Task LoadHardwareAsync()
    {
        var rotation = await _session.TryCallDeviceAsync("getDisplayRotation", ct: _cts.Token);
        if (rotation.ValueKind != JsonValueKind.Undefined)
        {
            var value = rotation.ValueKind == JsonValueKind.Object
                ? DeviceSettingsJson.Text(rotation, "rotation")
                : DeviceSettingsJson.StringResult(rotation);
            var box = AddChoice("Display rotation", string.IsNullOrEmpty(value) ? "0" : value, "0", "90", "180", "270");
            box.SelectionChanged += async (_, _) =>
            {
                if (_loading || box.SelectedItem is not ChoiceItem item) return;
                try
                {
                    await _session.CallDeviceAsync("setDisplayRotation", new { @params = new { rotation = item.Value } }, ct: _cts.Token);
                    StatusText.Text = "Display rotation saved.";
                }
                catch (Exception ex) { ShowError(ex.Message); }
            };
        }

        var sleep = await _session.TryCallDeviceAsync("getVideoSleepMode", ct: _cts.Token);
        if (sleep.ValueKind != JsonValueKind.Undefined)
        {
            var enabled = sleep.ValueKind == JsonValueKind.Object
                ? DeviceSettingsJson.Number(sleep, "duration", -1) >= 0
                : DeviceSettingsJson.Number(default, "", -1) >= 0 && false;
            if (sleep.ValueKind == JsonValueKind.Number)
                enabled = sleep.GetDouble() >= 0;
            AddToggle("Power-saving video sleep", enabled, async on =>
            {
                await _session.CallDeviceAsync("setVideoSleepMode", new { duration = on ? 90 : -1 }, ct: _cts.Token);
                StatusText.Text = on ? "Video sleep is on." : "Video sleep is off.";
            });
        }

        var backlight = await _session.TryCallDeviceAsync("getBacklightSettings", ct: _cts.Token);
        if (backlight.ValueKind == JsonValueKind.Object)
        {
            var brightness = AddField("Backlight brightness", DeviceSettingsJson.Text(backlight, "max_brightness"));
            var dim = AddField("Dim after (seconds, 0 never)", DeviceSettingsJson.Text(backlight, "dim_after"));
            var off = AddField("Turn off after (seconds, 0 never)", DeviceSettingsJson.Text(backlight, "off_after"));
            AddButtons(("Save backlight", async () =>
            {
                await _session.CallDeviceAsync("setBacklightSettings", new
                {
                    @params = new
                    {
                        max_brightness = ParseInt(brightness.Text, "Backlight brightness"),
                        dim_after = ParseInt(dim.Text, "Dim after"),
                        off_after = ParseInt(off.Text, "Turn off after"),
                    },
                }, ct: _cts.Token);
                StatusText.Text = "Backlight settings saved.";
            }));
        }

        var emulation = await _session.TryCallDeviceAsync("getUsbEmulationState", ct: _cts.Token);
        if (emulation.ValueKind != JsonValueKind.Undefined)
            AddToggle("USB emulation", DeviceSettingsJson.BoolResult(emulation), async on =>
            {
                await _session.CallDeviceAsync("setUsbEmulationState", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "USB emulation is on." : "USB emulation is off.";
            });

        var usbMice = await _session.TryCallDeviceAsync("getUsbDevices", ct: _cts.Token);
        if (UsbMouseDevices.TryParse(usbMice, out var mice))
        {
            AddToggle("Absolute mouse", mice.Absolute, async on =>
            {
                if (!Confirm("Changing USB mice reconnects the JetKVM to the target. Continue?")) 
                {
                    await ShowSectionAsync("Hardware", force: true);
                    return;
                }
                var latest = await _session.CallDeviceAsync("getUsbDevices", ct: _cts.Token);
                if (!UsbMouseDevices.TryParse(latest, out var current)) return;
                await _session.CallDeviceAsync("setUsbDevices", new Dictionary<string, object?>
                {
                    ["devices"] = JsonSerializer.SerializeToElement(current.WithMice(on, current.Relative)),
                }, TimeSpan.FromSeconds(15), _cts.Token);
                StatusText.Text = on ? "Absolute mouse is on." : "Absolute mouse is off.";
            });
            AddToggle("Relative mouse", mice.Relative, async on =>
            {
                if (!Confirm("Changing USB mice reconnects the JetKVM to the target. Continue?"))
                {
                    await ShowSectionAsync("Hardware", force: true);
                    return;
                }
                var latest = await _session.CallDeviceAsync("getUsbDevices", ct: _cts.Token);
                if (!UsbMouseDevices.TryParse(latest, out var current)) return;
                await _session.CallDeviceAsync("setUsbDevices", new Dictionary<string, object?>
                {
                    ["devices"] = JsonSerializer.SerializeToElement(current.WithMice(current.Absolute, on)),
                }, TimeSpan.FromSeconds(15), _cts.Token);
                StatusText.Text = on ? "Relative mouse is on." : "Relative mouse is off.";
            });
        }

        var pointer = await _session.TryCallDeviceAsync("getUsbPointerType", ct: _cts.Token);
        if (pointer.ValueKind != JsonValueKind.Undefined)
        {
            var current = DeviceSettingsJson.StringResult(pointer);
            var choices = current is "mouse" or "pen" or "touch"
                ? new[] { "mouse", "pen", "touch" }
                : ["absolute", "relative"];
            var box = AddChoice("USB pointer", current, choices);
            box.SelectionChanged += async (_, _) =>
            {
                if (_loading || box.SelectedItem is not ChoiceItem item) return;
                try
                {
                    await _session.CallDeviceAsync("setUsbPointerType", new { type = item.Value }, ct: _cts.Token);
                    StatusText.Text = "USB pointer set to " + item.Label + ".";
                }
                catch (Exception ex) { ShowError(ex.Message); }
            };
        }

        var usb = await _session.TryCallDeviceAsync("getUsbConfig", ct: _cts.Token);
        if (usb.ValueKind == JsonValueKind.Object)
        {
            AddNote($"USB identity: {DeviceSettingsJson.Text(usb, "manufacturer")} {DeviceSettingsJson.Text(usb, "product")}".Trim());
            var manufacturer = AddField("USB manufacturer", DeviceSettingsJson.Text(usb, "manufacturer"));
            var product = AddField("USB product", DeviceSettingsJson.Text(usb, "product"));
            var vendor = AddField("USB vendor ID", DeviceSettingsJson.Text(usb, "vendor_id"));
            var productId = AddField("USB product ID", DeviceSettingsJson.Text(usb, "product_id"));
            var serial = AddField("USB serial number", DeviceSettingsJson.Text(usb, "serial_number"));
            AddButtons(("Save USB identity", async () =>
            {
                if (!Confirm("Changing the USB identity reconnects the JetKVM to the target. Continue?")) return;
                var usbConfig = JsonNode.Parse(usb.GetRawText()) as JsonObject ?? new JsonObject();
                usbConfig["manufacturer"] = manufacturer.Text.Trim();
                usbConfig["product"] = product.Text.Trim();
                usbConfig["vendor_id"] = vendor.Text.Trim();
                usbConfig["product_id"] = productId.Text.Trim();
                usbConfig["serial_number"] = serial.Text.Trim();
                await _session.CallDeviceAsync("setUsbConfig", new Dictionary<string, object?> { ["usbConfig"] = JsonSerializer.SerializeToElement(usbConfig) }, ct: _cts.Token);
                StatusText.Text = "USB identity saved. The target USB link is reconnecting.";
            }));
        }
    }

    private async Task LoadAccessAsync()
    {
        var authMode = await _session.GetDeviceAuthModeAsync(_cts.Token) ?? "password";
        AddNote(authMode == "password" ? "This JetKVM uses a local password." : "This JetKVM has no local password.");

        var timeout = await _session.TryCallDeviceAsync("getLocalAuthSessionTimeout", ct: _cts.Token);
        if (timeout.ValueKind != JsonValueKind.Undefined)
        {
            var minutes = DeviceSettingsJson.StringResult(timeout);
            if (timeout.ValueKind == JsonValueKind.Number) minutes = timeout.GetRawText();
            var box = AddChoice("Session timeout", minutes, ("0", "Off"), ("5", "5 minutes"), ("15", "15 minutes"), ("30", "30 minutes"), ("60", "1 hour"));
            box.SelectionChanged += async (_, _) =>
            {
                if (_loading || box.SelectedItem is not ChoiceItem item) return;
                try
                {
                    await _session.CallDeviceAsync("setLocalAuthSessionTimeout", new { timeoutMinutes = int.Parse(item.Value) }, ct: _cts.Token);
                    StatusText.Text = "Session timeout saved.";
                }
                catch (Exception ex) { ShowError(ex.Message); }
            };
        }

        var tls = await _session.TryCallDeviceAsync("getTLSState", ct: _cts.Token);
        if (tls.ValueKind == JsonValueKind.Object)
        {
            var mode = DeviceSettingsJson.Text(tls, "mode");
            var box = AddChoice("HTTPS", string.IsNullOrEmpty(mode) ? "disabled" : mode,
                ("disabled", "Off"), ("self-signed", "Self-signed"), ("tailscale", "Tailscale"), ("custom", "Custom certificate"));
            var cert = AddField("Certificate", DeviceSettingsJson.Text(tls, "certificate"));
            var key = AddSecret("Private key");
            key.Password = DeviceSettingsJson.Text(tls, "privateKey");
            AddButtons(("Save HTTPS", async () =>
            {
                var chosen = Choice(box);
                if (chosen is "disabled" or "tailscale")
                {
                    if (!Confirm(chosen == "disabled"
                        ? "Turn HTTPS off? The session address will change to http."
                        : "Use the Tailscale certificate? The session may need to reconnect."))
                        return;
                }
                object state = chosen == "custom"
                    ? new { mode = chosen, certificate = cert.Text, privateKey = key.Password }
                    : new { mode = chosen };
                await _session.CallDeviceAsync("setTLSState", new { state }, ct: _cts.Token);
                StatusText.Text = "HTTPS settings saved. Reconnect if the address scheme changed.";
            }));
        }

        var hostnames = await _session.TryCallDeviceAsync("getExtraHostnames", ct: _cts.Token);
        if (hostnames.ValueKind == JsonValueKind.Array)
        {
            var text = string.Join(Environment.NewLine, hostnames.EnumerateArray().Select(n => n.GetString()).Where(n => !string.IsNullOrWhiteSpace(n)));
            var box = AddField("Other names for this JetKVM, one per line", text);
            box.AcceptsReturn = true;
            box.Height = 72;
            AddButtons(("Save names", async () =>
            {
                var list = box.Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                await _session.CallDeviceAsync("setExtraHostnames", new { hostnames = list }, ct: _cts.Token);
                StatusText.Text = "Host names saved.";
            }));
        }

        var local = await _session.TryCallDeviceAsync("getLocalAccess", ct: _cts.Token);
        if (local.ValueKind != JsonValueKind.Undefined)
            AddToggle("Local network access", DeviceSettingsJson.Flag(local, "enabled"), async on =>
            {
                if (!on && !Confirm("Turn off local network access? This PC may lose the session unless it is on Tailscale or WireGuard."))
                    throw new InvalidOperationException("Local network access was left on.");
                await _session.CallDeviceAsync("setLocalAccess", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "Local network access is on." : "Local network access is off.";
            });

        if (authMode == "password")
        {
            var oldPassword = AddSecret("Current password");
            var newPassword = AddSecret("New password");
            var confirm = AddSecret("Confirm new password");
            AddButtons(
                ("Change password", async () =>
                {
                    if (newPassword.Password.Length is < 8 or > 72)
                        throw new InvalidOperationException("The new password must be 8 to 72 characters.");
                    if (newPassword.Password != confirm.Password)
                        throw new InvalidOperationException("The new passwords do not match.");
                    var error = await _session.UpdateDevicePasswordAsync(oldPassword.Password, newPassword.Password, _cts.Token);
                    if (error != null) throw new InvalidOperationException(error);
                    RememberPassword(newPassword.Password);
                    oldPassword.Password = newPassword.Password = confirm.Password = "";
                    StatusText.Text = "Password changed.";
                }),
                ("Remove password", async () =>
                {
                    if (!Confirm("Remove the device password? Anyone on the network can then open this JetKVM.")) return;
                    var error = await _session.DeleteDevicePasswordAsync(oldPassword.Password, _cts.Token);
                    if (error != null) throw new InvalidOperationException(error);
                    RememberPassword(null);
                    oldPassword.Password = "";
                    StatusText.Text = "Password removed.";
                }));
        }
        else
        {
            var newPassword = AddSecret("New password");
            var confirm = AddSecret("Confirm new password");
            AddButtons(("Set password", async () =>
            {
                if (newPassword.Password.Length is < 8 or > 72)
                    throw new InvalidOperationException("The password must be 8 to 72 characters.");
                if (newPassword.Password != confirm.Password)
                    throw new InvalidOperationException("The passwords do not match.");
                var error = await _session.CreateDevicePasswordAsync(newPassword.Password, _cts.Token);
                if (error != null) throw new InvalidOperationException(error);
                RememberPassword(newPassword.Password);
                newPassword.Password = confirm.Password = "";
                StatusText.Text = "Password set.";
            }));
        }

        var api = await _session.TryCallDeviceAsync("getApiAccess", ct: _cts.Token);
        if (api.ValueKind != JsonValueKind.Undefined)
            AddToggle("Allow agents and API access", DeviceSettingsJson.Flag(api, "enabled") || DeviceSettingsJson.BoolResult(api), async on =>
            {
                await _session.CallDeviceAsync("setApiAccessEnabled", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "API access is on." : "API access is off.";
            });
    }

    private async Task LoadCloudAsync()
    {
        var cloud = await _session.CallDeviceAsync("getCloudState", ct: _cts.Token);
        var connected = DeviceSettingsJson.Flag(cloud, "connected");
        var apiUrl = DeviceSettingsJson.Text(cloud, "url");
        var appUrl = DeviceSettingsJson.Text(cloud, "appUrl");
        AddNote(connected ? "This JetKVM is adopted by the cloud." : "This JetKVM is not adopted by the cloud.");
        var api = AddField("Cloud API URL", string.IsNullOrEmpty(apiUrl) ? "https://api.jetkvm.com" : apiUrl);
        var app = AddField("Cloud app URL", string.IsNullOrEmpty(appUrl) ? "https://app.jetkvm.com" : appUrl);
        if (connected)
        {
            AddButtons(("Deregister from cloud", async () =>
            {
                if (!Confirm("Deregister this JetKVM from the cloud?")) return;
                await _session.CallDeviceAsync("deregisterDevice", ct: _cts.Token);
                StatusText.Text = "The JetKVM was deregistered.";
                await ShowSectionAsync("Cloud", force: true);
            }));
            return;
        }

        AddButtons(("Adopt with cloud", async () =>
        {
            await _session.CallDeviceAsync("setCloudUrl", new { apiUrl = api.Text.Trim(), appUrl = app.Text.Trim() }, ct: _cts.Token);
            var token = await _session.CallDeviceAsync("startCloudAdoption", ct: _cts.Token);
            var adoption = DeviceSettingsJson.StringResult(token);
            var deviceId = DeviceSettingsJson.StringResult(await _session.CallDeviceAsync("getDeviceID", ct: _cts.Token));
            if (adoption.Length == 0 || deviceId.Length == 0)
                throw new InvalidOperationException("The device did not return a cloud adoption link.");
            var returnTo = Uri.EscapeDataString(_session.DeviceBaseUri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/adopt?state=" + Uri.EscapeDataString(adoption));
            var url = $"{app.Text.Trim().TrimEnd('/')}/signup?deviceId={Uri.EscapeDataString(deviceId)}&returnTo={returnTo}";
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            StatusText.Text = "Cloud adoption opened in the browser.";
        }));
    }

    private async Task LoadRemoteAsync()
    {
        var tailscale = await _session.TryCallDeviceAsync("getTailscaleStatus", ct: _cts.Token);
        if (tailscale.ValueKind == JsonValueKind.Object)
        {
            var state = DeviceSettingsJson.Text(tailscale, "backendState");
            var name = DeviceSettingsJson.Text(tailscale, "tailnet");
            AddNote("Tailscale: " + (state.Length == 0 ? (DeviceSettingsJson.Flag(tailscale, "running") ? "running" : "stopped") : state)
                + (name.Length == 0 ? "" : " · " + name));
            AddToggle("Tailscale", DeviceSettingsJson.Flag(tailscale, "enabled") || DeviceSettingsJson.Flag(tailscale, "running"), async on =>
            {
                await _session.CallDeviceAsync("setTailscaleEnabled", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "Tailscale is on." : "Tailscale is off.";
            });
            var control = AddField("Tailscale control URL", DeviceSettingsJson.Text(tailscale, "controlURL"));
            var authKey = AddSecret("Tailscale auth key");
            AddButtons(
                ("Save control URL", async () =>
                {
                    await _session.CallDeviceAsync("setTailscaleControlURL", new { controlURL = control.Text.Trim() }, ct: _cts.Token);
                    StatusText.Text = "Tailscale control URL saved.";
                }),
                ("Log in to Tailscale", async () =>
                {
                    if (authKey.Password.Length == 0) throw new InvalidOperationException("Enter a Tailscale auth key.");
                    await _session.CallDeviceAsync("loginTailscale", new { authKey = authKey.Password }, ct: _cts.Token);
                    authKey.Password = "";
                    StatusText.Text = "Tailscale login requested.";
                }),
                ("Log out of Tailscale", async () =>
                {
                    await _session.CallDeviceAsync("logoutTailscale", ct: _cts.Token);
                    StatusText.Text = "Tailscale logged out.";
                }));
            var loginUrl = DeviceSettingsJson.Text(tailscale, "authURL");
            if (loginUrl.Length > 0)
                AddButtons(("Open Tailscale login", () =>
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(loginUrl) { UseShellExecute = true });
                    return Task.CompletedTask;
                }));
        }

        var netbird = await _session.TryCallDeviceAsync("getNetbirdStatus", ct: _cts.Token);
        if (netbird.ValueKind == JsonValueKind.Object)
        {
            AddNote("NetBird: " + DeviceSettingsJson.Text(netbird, "state"));
            AddToggle("NetBird", DeviceSettingsJson.Flag(netbird, "enabled"), async on =>
            {
                await _session.CallDeviceAsync("setNetbirdEnabled", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "NetBird is on." : "NetBird is off.";
            });
            var setup = AddSecret("NetBird setup key");
            AddButtons(
                ("Log in to NetBird", async () =>
                {
                    if (setup.Password.Length == 0) throw new InvalidOperationException("Enter a NetBird setup key.");
                    await _session.CallDeviceAsync("loginNetbird", new { setupKey = setup.Password }, ct: _cts.Token);
                    setup.Password = "";
                    StatusText.Text = "NetBird login requested.";
                }),
                ("Log out of NetBird", async () =>
                {
                    await _session.CallDeviceAsync("logoutNetbird", ct: _cts.Token);
                    StatusText.Text = "NetBird logged out.";
                }));
        }

        var vnc = await _session.TryCallDeviceAsync("getVNCState", ct: _cts.Token);
        if (vnc.ValueKind == JsonValueKind.Object)
        {
            AddToggle("VNC", DeviceSettingsJson.Flag(vnc, "enabled"), async on =>
            {
                await _session.CallDeviceAsync("setVNCEnabled", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "VNC is on." : "VNC is off.";
            });
            var password = AddSecret("VNC password");
            AddButtons(("Save VNC password", async () =>
            {
                await _session.CallDeviceAsync("setVNCPassword", new { password = password.Password }, ct: _cts.Token);
                password.Password = "";
                StatusText.Text = "VNC password saved.";
            }));
        }

        var wireguard = await _session.TryCallDeviceAsync("getWireguardStatus", ct: _cts.Token);
        if (wireguard.ValueKind != JsonValueKind.Undefined)
            AddNote("WireGuard: " + (wireguard.ValueKind == JsonValueKind.Object
                ? (DeviceSettingsJson.Flag(wireguard, "enabled") || DeviceSettingsJson.Flag(wireguard, "running") ? "on" : "off")
                : wireguard.GetRawText()));
    }

    private async Task LoadMqttAsync()
    {
        var settings = await _session.CallDeviceAsync("getMqttSettings", ct: _cts.Token);
        var status = await _session.TryCallDeviceAsync("getMqttStatus", ct: _cts.Token);
        AddNote(status.ValueKind == JsonValueKind.Object && DeviceSettingsJson.Flag(status, "connected")
            ? "MQTT is connected."
            : "MQTT is not connected.");

        var enabled = DeviceSettingsJson.Flag(settings, "enabled");
        var broker = AddField("Broker", DeviceSettingsJson.Text(settings, "broker"));
        var port = AddField("Port", DeviceSettingsJson.Text(settings, "port"));
        var username = AddField("Username", DeviceSettingsJson.Text(settings, "username"));
        var password = AddSecret("Password");
        password.Password = DeviceSettingsJson.Text(settings, "password");
        var topic = AddField("Base topic", DeviceSettingsJson.Text(settings, "base_topic"));
        var useTls = DeviceSettingsJson.Flag(settings, "use_tls");
        var insecure = DeviceSettingsJson.Flag(settings, "tls_insecure");
        var discovery = DeviceSettingsJson.Flag(settings, "enable_ha_discovery");
        var actions = DeviceSettingsJson.Flag(settings, "enable_actions");
        var macros = DeviceSettingsJson.Flag(settings, "enable_keyboard_macros");
        var tlsBox = AddToggle("Use TLS", useTls, _ => Task.CompletedTask);
        var insecureBox = AddToggle("Allow an untrusted MQTT certificate", insecure, _ => Task.CompletedTask);
        var discoveryBox = AddToggle("Home Assistant discovery", discovery, _ => Task.CompletedTask);
        var actionsBox = AddToggle("Allow MQTT actions", actions, _ => Task.CompletedTask);
        var macrosBox = AddToggle("Allow MQTT keyboard macros", macros, _ => Task.CompletedTask);
        var enabledBox = AddToggle("Enable MQTT", enabled, _ => Task.CompletedTask);

        Dictionary<string, object?> Payload() => new()
        {
            ["enabled"] = enabledBox.IsChecked == true,
            ["broker"] = broker.Text.Trim(),
            ["port"] = ParseInt(port.Text, "Port"),
            ["username"] = username.Text,
            ["password"] = password.Password,
            ["base_topic"] = topic.Text.Trim(),
            ["use_tls"] = tlsBox.IsChecked == true,
            ["tls_insecure"] = insecureBox.IsChecked == true,
            ["enable_ha_discovery"] = discoveryBox.IsChecked == true,
            ["enable_actions"] = actionsBox.IsChecked == true,
            ["enable_keyboard_macros"] = macrosBox.IsChecked == true,
            ["debounce_ms"] = (int)DeviceSettingsJson.Number(settings, "debounce_ms", 500),
        };

        AddButtons(
            ("Test connection", async () =>
            {
                var result = await _session.CallDeviceAsync("testMqttConnection", new Dictionary<string, object?> { ["settings"] = Payload() }, ct: _cts.Token);
                if (!DeviceSettingsJson.Flag(result, "success"))
                    throw new InvalidOperationException(DeviceSettingsJson.Text(result, "error") is { Length: > 0 } err ? err : "The MQTT broker did not accept the connection.");
                StatusText.Text = "The MQTT broker accepted the connection.";
            }),
            ("Save MQTT", async () =>
            {
                await _session.CallDeviceAsync("setMqttSettings", new Dictionary<string, object?> { ["settings"] = Payload() }, ct: _cts.Token);
                StatusText.Text = "MQTT settings saved.";
            }));
    }

    private async Task LoadAdvancedAsync()
    {
        var loopback = await _session.TryCallDeviceAsync("getLocalLoopbackOnly", ct: _cts.Token);
        if (loopback.ValueKind != JsonValueKind.Undefined)
            AddToggle("Local loopback only", DeviceSettingsJson.BoolResult(loopback), async on =>
            {
                if (on && !Confirm("Limit this JetKVM to loopback? This PC will lose the session."))
                    throw new InvalidOperationException("Loopback-only was left off.");
                await _session.CallDeviceAsync("setLocalLoopbackOnly", new { enabled = on }, ct: _cts.Token);
                StatusText.Text = on ? "Loopback-only is on." : "Loopback-only is off.";
            });

        var level = await _session.TryCallDeviceAsync("getDefaultLogLevel", ct: _cts.Token);
        if (level.ValueKind != JsonValueKind.Undefined)
        {
            var box = AddChoice("Log level", DeviceSettingsJson.StringResult(level), "TRACE", "DEBUG", "INFO", "WARN", "ERROR");
            box.SelectionChanged += async (_, _) =>
            {
                if (_loading || box.SelectedItem is not ChoiceItem item) return;
                try
                {
                    await _session.CallDeviceAsync("setDefaultLogLevel", new { level = item.Value }, ct: _cts.Token);
                    StatusText.Text = "Log level saved.";
                }
                catch (Exception ex) { ShowError(ex.Message); }
            };
        }

        var ssh = await _session.TryCallDeviceAsync("getSSHKeyState", ct: _cts.Token);
        if (ssh.ValueKind != JsonValueKind.Undefined)
        {
            var key = AddField("SSH public key", DeviceSettingsJson.StringResult(ssh));
            key.AcceptsReturn = true;
            key.Height = 80;
            AddButtons(("Save SSH key", async () =>
            {
                await _session.CallDeviceAsync("setSSHKeyState", new { sshKey = key.Text.Trim() }, ct: _cts.Token);
                StatusText.Text = "SSH key saved.";
            }));
        }

        var dev = await _session.TryCallDeviceAsync("getDevModeState", ct: _cts.Token);
        if (dev.ValueKind != JsonValueKind.Undefined)
        {
            var on = dev.ValueKind == JsonValueKind.Object
                ? DeviceSettingsJson.Flag(dev, "enabled")
                : DeviceSettingsJson.BoolResult(dev);
            AddToggle("Developer mode", on, async enabled =>
            {
                await _session.CallDeviceAsync("setDevModeState", new { enabled }, ct: _cts.Token);
                StatusText.Text = enabled ? "Developer mode is on." : "Developer mode is off.";
            });
        }
    }

    private void LoadOsServices()
    {
        AddNote("Clipboard sharing, file transfer, video streaming, and the terminal are JetKVM OS Services settings.");
        AddButtons(("Open OS Services", () =>
        {
            var dialog = new OsServicesDialog(_session) { Owner = this };
            dialog.ShowDialog();
            return Task.CompletedTask;
        }));
    }

    private void RememberPassword(string? password)
    {
        _passwordChanged?.Invoke(password);
        if (_device.ProtectedPassword == null && password != null) return;
        _device.SetPassword(password);
        var stored = DeviceStore.Default.Load().FirstOrDefault(d => d.Id == _device.Id);
        if (stored == null) return;
        stored.ProtectedPassword = _device.ProtectedPassword;
        DeviceStore.Default.Upsert(stored);
    }

    private TextBlock AddNote(string text)
    {
        var block = new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 12),
            Foreground = (System.Windows.Media.Brush)FindResource("TextFillColorSecondaryBrush"),
        };
        SectionBody.Children.Add(block);
        return block;
    }

    private TextBox AddField(string label, string value)
    {
        SectionBody.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) });
        var box = new TextBox { Text = value, Margin = new Thickness(0, 0, 0, 8) };
        SectionBody.Children.Add(box);
        return box;
    }

    private PasswordBox AddSecret(string label)
    {
        SectionBody.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) });
        var box = new PasswordBox { Margin = new Thickness(0, 0, 0, 8) };
        SectionBody.Children.Add(box);
        return box;
    }

    private ComboBox AddChoice(string label, string selected, params string[] values) =>
        AddChoice(label, selected, values.Select(v => (v, v)).ToArray());

    private ComboBox AddChoice(string label, string selected, params (string Value, string Label)[] values)
    {
        SectionBody.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 4, 0, 4) });
        var box = new ComboBox { Margin = new Thickness(0, 0, 0, 8), DisplayMemberPath = nameof(ChoiceItem.Label) };
        foreach (var value in values)
            box.Items.Add(new ChoiceItem(value.Value, value.Label));
        if (!values.Any(v => v.Value == selected) && selected.Length > 0)
            box.Items.Add(new ChoiceItem(selected, selected));
        box.SelectedItem = box.Items.OfType<ChoiceItem>().FirstOrDefault(item => item.Value == selected) ?? box.Items.OfType<ChoiceItem>().FirstOrDefault();
        SectionBody.Children.Add(box);
        return box;
    }

    private ToggleSwitch AddToggle(string label, bool value, Func<bool, Task> changed)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var toggle = new ToggleSwitch { IsChecked = value, HorizontalAlignment = HorizontalAlignment.Right };
        var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(toggle, Dock.Right);
        row.Children.Add(toggle);
        row.Children.Add(text);
        toggle.Checked += async (_, _) => await RunToggleAsync(toggle, true, changed);
        toggle.Unchecked += async (_, _) => await RunToggleAsync(toggle, false, changed);
        SectionBody.Children.Add(row);
        return toggle;
    }

    private async Task RunToggleAsync(ToggleSwitch toggle, bool value, Func<bool, Task> changed)
    {
        if (_loading) return;
        try
        {
            ErrorText.Text = "";
            await changed(value);
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            _loading = true;
            toggle.IsChecked = !value;
            _loading = false;
        }
    }

    private void AddButtons(params (string Label, Func<Task> Action)[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 8, 0, 8) };
        foreach (var (label, action) in buttons)
        {
            var button = new Button { Content = label, Margin = new Thickness(0, 0, 8, 8), MinWidth = 120 };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                ErrorText.Text = "";
                try { await action(); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { ShowError(ex.Message); }
                finally { button.IsEnabled = true; }
            };
            row.Children.Add(button);
        }
        SectionBody.Children.Add(row);
    }

    private static string Choice(ComboBox box) => box.SelectedItem is ChoiceItem item ? item.Value : "";

    private static string NodeText(JsonObject? node, string name)
    {
        if (node == null || node[name] == null) return "";
        return node[name]!.ToString();
    }

    private static bool NetworkNeedsConfirm(JsonObject before, JsonObject after)
    {
        foreach (var name in new[] { "hostname", "ipv4_mode", "ipv6_mode" })
            if (NodeText(before, name) != NodeText(after, name)) return true;
        var oldStatic = before["ipv4_static"] as JsonObject;
        var newStatic = after["ipv4_static"] as JsonObject;
        foreach (var name in new[] { "address", "netmask", "gateway" })
            if (NodeText(oldStatic, name) != NodeText(newStatic, name)) return true;
        return false;
    }

    private static string NormalizeQuality(string value) => value switch
    {
        "1.0" or "1" => "1",
        "0.50" or "0.5" => "0.5",
        "0.10" or "0.1" => "0.1",
        _ => value,
    };

    private static int ParseInt(string text, string label) =>
        int.TryParse(text.Trim(), out var value) ? value : throw new InvalidOperationException(label + " must be a whole number.");

    private bool Confirm(string message) =>
        System.Windows.MessageBox.Show(this, message, "JetKVM settings", System.Windows.MessageBoxButton.YesNo, MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes;

    private void ShowError(string message) => ErrorText.Text = message;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private sealed record ChoiceItem(string Value, string Label);
}
