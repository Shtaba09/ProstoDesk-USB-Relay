using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AbsorberServiceTool
{
    internal sealed class MainForm : Form
    {
        private readonly CoreRunner _core;
        private readonly ComboBox _printerBox = new ComboBox();
        private readonly ComboBox _profileBox = new ComboBox();
        private readonly Button _refreshButton = new Button();
        private readonly Button _readButton = new Button();
        private readonly Button _dumpButton = new Button();
        private readonly Button _resetButton = new Button();
        private readonly Button _openFolderButton = new Button();
        private readonly Button _logButton = new Button();
        private readonly CheckBox _traceCheck = new CheckBox();
        private readonly Label _modelValue = new Label();
        private readonly Label _profileValue = new Label();
        private readonly Label _supportValue = new Label();
        private readonly Label _protocolValue = new Label();
        private readonly Label _overallPercent = new Label();
        private readonly ProgressBar _overallBar = new ProgressBar();
        private readonly DataGridView _grid = new DataGridView();
        private readonly RichTextBox _log = new RichTextBox();
        private readonly Panel _logPanel = new Panel();
        private readonly ProgressBar _busy = new ProgressBar();
        private readonly ToolStripStatusLabel _status = new ToolStripStatusLabel();
        private readonly Label _warning = new Label();
        private List<PrinterDevice> _devices = new List<PrinterDevice>();
        private bool _isBusy;

        private static readonly Color Bg = Color.FromArgb(244, 246, 249);
        private static readonly Color Card = Color.White;
        private static readonly Color Ink = Color.FromArgb(35, 42, 52);
        private static readonly Color Muted = Color.FromArgb(103, 114, 129);
        private static readonly Color Accent = Color.FromArgb(33, 120, 220);
        private static readonly Color Danger = Color.FromArgb(204, 58, 58);
        private static readonly Color Warn = Color.FromArgb(190, 125, 20);
        private static readonly Color Good = Color.FromArgb(30, 142, 88);

        public MainForm()
        {
            Text = "Absorber Service Tool";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(940, 660);
            Size = new Size(1100, 760);
            BackColor = Bg;
            Font = new Font("Segoe UI", 9F, FontStyle.Regular, GraphicsUnit.Point);
            Icon = SystemIcons.Application;

            try
            {
                _core = new CoreRunner();
            }
            catch (Exception ex)
            {
                MessageBox.Show("Не вдалося підготувати USB-ядро:\n\n" + ex.Message, "Absorber Service Tool", MessageBoxButtons.OK, MessageBoxIcon.Error);
                throw;
            }

            BuildUi();
            Shown += async (s, e) => await InitialLoadAsync();
        }

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(18, 14, 18, 10),
                BackColor = Bg
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 94));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildDevicePanel(), 0, 1);
            root.Controls.Add(BuildContent(), 0, 2);
            root.Controls.Add(BuildActions(), 0, 3);

            _logPanel.Dock = DockStyle.Fill;
            _logPanel.Padding = new Padding(0, 8, 0, 0);
            _logPanel.BackColor = Bg;
            _log.Dock = DockStyle.Fill;
            _log.ReadOnly = true;
            _log.BackColor = Color.FromArgb(30, 34, 40);
            _log.ForeColor = Color.Gainsboro;
            _log.BorderStyle = BorderStyle.FixedSingle;
            _log.Font = new Font("Consolas", 8.5F);
            _log.WordWrap = false;
            _logPanel.Controls.Add(_log);
            root.Controls.Add(_logPanel, 0, 4);

            var statusStrip = new StatusStrip { SizingGrip = false, BackColor = Color.White };
            _status.Text = "Готово";
            statusStrip.Items.Add(_status);
            statusStrip.Dock = DockStyle.Bottom;
            Controls.Add(statusStrip);

            _busy.Style = ProgressBarStyle.Marquee;
            _busy.MarqueeAnimationSpeed = 28;
            _busy.Visible = false;
            _busy.Height = 3;
            _busy.Dock = DockStyle.Top;
            Controls.Add(_busy);

            _logButton.Click += (s, e) => ToggleLog(root);
            _refreshButton.Click += async (s, e) => await RefreshDevicesAsync();
            _readButton.Click += async (s, e) => await ReadStateAsync();
            _dumpButton.Click += async (s, e) => await DumpAsync();
            _resetButton.Click += async (s, e) => await ResetAsync();
            _openFolderButton.Click += (s, e) => OpenWorkFolder();
            _printerBox.SelectedIndexChanged += (s, e) => UpdateSelectedDeviceUi();
            _profileBox.SelectedIndexChanged += (s, e) => UpdateResetAvailability();
        }

        private Control BuildHeader()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = Bg };
            var title = new Label
            {
                AutoSize = true,
                Text = "Absorber Service Tool",
                Font = new Font("Segoe UI Semibold", 20F),
                ForeColor = Ink,
                Location = new Point(2, 2)
            };
            var sub = new Label
            {
                AutoSize = true,
                Text = ".NET Framework 4.8 • Epson reset / EPSON-CTRL / D4 • Canon detection",
                Font = new Font("Segoe UI", 9F),
                ForeColor = Muted,
                Location = new Point(5, 43)
            };
            panel.Controls.Add(title);
            panel.Controls.Add(sub);
            return panel;
        }

        private Control BuildDevicePanel()
        {
            var card = CardPanel();
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 2,
                Padding = new Padding(14, 10, 14, 8)
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 105));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 22));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            table.Controls.Add(FieldCaption("Принтер"), 0, 0);
            table.Controls.Add(FieldCaption("Профіль"), 2, 0);

            _printerBox.Dock = DockStyle.Fill;
            _printerBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _printerBox.Margin = new Padding(0, 2, 8, 4);
            table.Controls.Add(_printerBox, 0, 1);

            ConfigureButton(_refreshButton, "Оновити", Accent, Color.White);
            _refreshButton.Dock = DockStyle.Fill;
            _refreshButton.Margin = new Padding(0, 2, 14, 4);
            table.Controls.Add(_refreshButton, 1, 1);

            _profileBox.Dock = DockStyle.Fill;
            _profileBox.DropDownStyle = ComboBoxStyle.DropDownList;
            _profileBox.Margin = new Padding(0, 2, 8, 4);
            table.Controls.Add(_profileBox, 2, 1);

            _traceCheck.Text = "Trace";
            _traceCheck.Dock = DockStyle.Fill;
            _traceCheck.TextAlign = ContentAlignment.MiddleLeft;
            _traceCheck.ForeColor = Muted;
            table.Controls.Add(_traceCheck, 3, 1);

            card.Controls.Add(table);
            return card;
        }

        private Control BuildContent()
        {
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(0, 12, 0, 0)
            };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 300));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            table.Controls.Add(BuildInfoCard(), 0, 0);
            table.Controls.Add(BuildCountersCard(), 1, 0);
            return table;
        }

        private Control BuildInfoCard()
        {
            var card = CardPanel();
            card.Margin = new Padding(0, 0, 12, 0);
            var box = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 10,
                Padding = new Padding(16, 14, 16, 14)
            };
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 18));
            box.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            box.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            box.Controls.Add(new Label { Text = "Інформація про принтер", AutoSize = true, Font = new Font("Segoe UI Semibold", 12F), ForeColor = Ink }, 0, 0);
            box.Controls.Add(FieldCaption("Модель"), 0, 1);
            ConfigureValue(_modelValue, "—"); box.Controls.Add(_modelValue, 0, 2);
            box.Controls.Add(FieldCaption("Профіль скидання"), 0, 3);
            ConfigureValue(_profileValue, "—"); box.Controls.Add(_profileValue, 0, 4);
            box.Controls.Add(FieldCaption("Підтримка"), 0, 5);
            ConfigureValue(_supportValue, "—"); box.Controls.Add(_supportValue, 0, 6);
            box.Controls.Add(FieldCaption("Протокол / CMD"), 0, 7);
            ConfigureValue(_protocolValue, "—"); box.Controls.Add(_protocolValue, 0, 8);

            _warning.Dock = DockStyle.Fill;
            _warning.TextAlign = ContentAlignment.BottomLeft;
            _warning.ForeColor = Warn;
            _warning.Font = new Font("Segoe UI", 8.5F);
            _warning.Text = "Скидання лічильника виконуй лише після обслуговування фізичного абсорбера.";
            box.Controls.Add(_warning, 0, 9);

            card.Controls.Add(box);
            return card;
        }

        private Control BuildCountersCard()
        {
            var card = CardPanel();
            var table = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16, 14, 16, 14)
            };
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            table.Controls.Add(new Label { Text = "Стан абсорбера", AutoSize = true, Font = new Font("Segoe UI Semibold", 12F), ForeColor = Ink }, 0, 0);

            var overall = new Panel { Dock = DockStyle.Fill };
            _overallPercent.Text = "—";
            _overallPercent.Font = new Font("Segoe UI Semibold", 22F);
            _overallPercent.ForeColor = Ink;
            _overallPercent.Location = new Point(0, 0);
            _overallPercent.AutoSize = true;
            _overallBar.Location = new Point(85, 10);
            _overallBar.Size = new Size(440, 24);
            _overallBar.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            overall.Controls.Add(_overallPercent);
            overall.Controls.Add(_overallBar);
            overall.Resize += (s, e) => _overallBar.Width = Math.Max(100, overall.ClientSize.Width - 95);
            table.Controls.Add(overall, 0, 1);

            table.Controls.Add(new Label { Text = "Лічильники", AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI Semibold", 9F) }, 0, 2);

            ConfigureGrid();
            table.Controls.Add(_grid, 0, 3);
            card.Controls.Add(table);
            return card;
        }

        private Control BuildActions()
        {
            var panel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false,
                Padding = new Padding(0, 12, 0, 4),
                BackColor = Bg
            };
            ConfigureButton(_readButton, "Прочитати стан", Accent, Color.White);
            ConfigureButton(_dumpButton, "Зберегти дамп EEPROM", Color.FromArgb(74, 85, 104), Color.White);
            ConfigureButton(_resetButton, "Скинути абсорбер до 0%", Danger, Color.White);
            ConfigureButton(_openFolderButton, "Відкрити папку", Color.White, Ink, true);
            ConfigureButton(_logButton, "Технічний журнал", Color.White, Ink, true);

            _readButton.Width = 150;
            _dumpButton.Width = 190;
            _resetButton.Width = 205;
            _openFolderButton.Width = 145;
            _logButton.Width = 155;
            foreach (Control c in new Control[] { _readButton, _dumpButton, _resetButton, _openFolderButton, _logButton })
            {
                c.Height = 38;
                c.Margin = new Padding(0, 0, 10, 0);
                panel.Controls.Add(c);
            }
            return panel;
        }

        private static Panel CardPanel()
        {
            return new Panel { Dock = DockStyle.Fill, BackColor = Card, BorderStyle = BorderStyle.FixedSingle };
        }

        private static Label FieldCaption(string text)
        {
            return new Label { Text = text, AutoSize = true, ForeColor = Muted, Font = new Font("Segoe UI", 8.5F), Dock = DockStyle.Bottom };
        }

        private static void ConfigureValue(Label label, string text)
        {
            label.Text = text;
            label.Dock = DockStyle.Fill;
            label.TextAlign = ContentAlignment.MiddleLeft;
            label.ForeColor = Ink;
            label.Font = new Font("Segoe UI Semibold", 10.5F);
            label.AutoEllipsis = true;
        }

        private static void ConfigureButton(Button b, string text, Color back, Color fore, bool border = false)
        {
            b.Text = text;
            b.BackColor = back;
            b.ForeColor = fore;
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = border ? 1 : 0;
            b.FlatAppearance.BorderColor = Color.FromArgb(205, 211, 219);
            b.Cursor = Cursors.Hand;
            b.Font = new Font("Segoe UI Semibold", 9F);
        }

        private void ConfigureGrid()
        {
            _grid.Dock = DockStyle.Fill;
            _grid.AllowUserToAddRows = false;
            _grid.AllowUserToDeleteRows = false;
            _grid.AllowUserToResizeRows = false;
            _grid.ReadOnly = true;
            _grid.RowHeadersVisible = false;
            _grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            _grid.BackgroundColor = Color.White;
            _grid.BorderStyle = BorderStyle.FixedSingle;
            _grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            _grid.EnableHeadersVisualStyles = false;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(245, 247, 250);
            _grid.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            _grid.ColumnHeadersDefaultCellStyle.Font = new Font("Segoe UI Semibold", 9F);
            _grid.DefaultCellStyle.SelectionBackColor = Color.FromArgb(225, 238, 252);
            _grid.DefaultCellStyle.SelectionForeColor = Ink;
            _grid.Columns.Add("Name", "Лічильник");
            _grid.Columns.Add("Percent", "%");
            _grid.Columns.Add("Raw", "Raw");
            _grid.Columns.Add("Address", "EEPROM адреси");
            _grid.Columns[0].FillWeight = 160;
            _grid.Columns[1].FillWeight = 55;
            _grid.Columns[2].FillWeight = 65;
            _grid.Columns[3].FillWeight = 130;
        }

        private async Task InitialLoadAsync()
        {
            try
            {
                SetBusy(true, "Завантаження профілів...");
                var profiles = await _core.ListProfilesAsync();
                _profileBox.Items.Clear();
                _profileBox.Items.Add("Авто");
                foreach (var p in profiles.Distinct(StringComparer.OrdinalIgnoreCase)) _profileBox.Items.Add(p);
                _profileBox.SelectedIndex = 0;
                await RefreshDevicesAsync(false);
            }
            catch (Exception ex)
            {
                ShowError(ex.Message);
            }
            finally { SetBusy(false, "Готово"); }
        }

        private async Task RefreshDevicesAsync(bool manageBusy = true)
        {
            if (_isBusy && manageBusy) return;
            try
            {
                if (manageBusy) SetBusy(true, "Пошук USB-принтерів...");
                _devices = await _core.ListDevicesAsync();
                _printerBox.Items.Clear();
                foreach (var d in _devices) _printerBox.Items.Add(d);
                if (_printerBox.Items.Count > 0)
                {
                    _printerBox.SelectedIndex = 0;
                    Log("Знайдено принтерів: " + _devices.Count);
                }
                else
                {
                    ClearInfo();
                    _supportValue.Text = "USB-принтер не знайдено";
                    _supportValue.ForeColor = Danger;
                    Log("USBPRINT пристроїв не знайдено.");
                }
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { if (manageBusy) SetBusy(false, "Готово"); }
        }

        private static bool IsEpsonDevice(PrinterDevice d)
        {
            if (d == null) return false;
            if (string.Equals(d.Manufacturer, "EPSON", StringComparison.OrdinalIgnoreCase)) return true;
            if (!string.IsNullOrWhiteSpace(d.Path) && d.Path.IndexOf("vid_04b8", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return !string.IsNullOrWhiteSpace(d.Commands) &&
                   (d.Commands.IndexOf("ESCPL2", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    d.Commands.IndexOf("D4", StringComparison.OrdinalIgnoreCase) >= 0 ||
                    d.Commands.IndexOf("ESCPR", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        private void UpdateSelectedDeviceUi()
        {
            var d = SelectedDevice;
            if (d == null)
            {
                ClearInfo();
                return;
            }
            _modelValue.Text = string.IsNullOrWhiteSpace(d.Model) ? "—" : d.Model;
            _profileValue.Text = d.Supported ? d.Profile : "Не визначено";
            _protocolValue.Text = string.IsNullOrWhiteSpace(d.Commands) ? "—" : d.Commands;
            bool isEpson = IsEpsonDevice(d);
            if (!isEpson)
            {
                _supportValue.Text = string.Equals(d.Manufacturer, "CANON", StringComparison.OrdinalIgnoreCase)
                    ? "Canon визначено • reset backend ще не доданий"
                    : "Виробник визначений • reset не підтримується";
                _supportValue.ForeColor = Warn;
            }
            else
            {
                _supportValue.Text = d.Supported ? "Підтримується" : "Epson визначено • reset-профіль відсутній";
                _supportValue.ForeColor = d.Supported ? Good : Warn;
            }
            if (d.Supported)
            {
                int idx = _profileBox.FindStringExact(d.Profile);
                if (idx >= 0 && _profileBox.SelectedIndex == 0) { /* keep Auto */ }
            }
            UpdateResetAvailability();
        }

        private void UpdateResetAvailability()
        {
            var d = SelectedDevice;
            bool manual = _profileBox.SelectedIndex > 0;
            bool isEpson = d != null && IsEpsonDevice(d);
            _resetButton.Enabled = !_isBusy && d != null && isEpson && (d.Supported || manual);
            _readButton.Enabled = !_isBusy && d != null;
            _dumpButton.Enabled = !_isBusy && d != null && isEpson && (d.Supported || manual);
            if (d != null && !isEpson)
            {
                _warning.Text = "Для цього виробника EEPROM/reset backend ще не реалізований. Epson-профілі заблоковано.";
                _warning.ForeColor = Warn;
            }
            else if (manual && d != null && !d.Supported)
            {
                _warning.Text = "УВАГА: профіль вибрано вручну. Запис EEPROM може пошкодити конфігурацію несумісної моделі.";
                _warning.ForeColor = Danger;
            }
            else
            {
                _warning.Text = "Скидання лічильника виконуй лише після обслуговування фізичного абсорбера.";
                _warning.ForeColor = Warn;
            }
        }

        private async Task ReadStateAsync()
        {
            var d = SelectedDevice;
            if (d == null || _isBusy) return;
            try
            {
                SetBusy(true, "Читання стану абсорбера...");
                Log("=== READ INFO ===");
                var x = await _core.ReadInfoAsync(d.Index, SelectedProfileOverride, _traceCheck.Checked);
                Log(x.Item2.Combined);
                ShowInfo(x.Item1);
                _status.Text = "Стан прочитано";
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { SetBusy(false, "Готово"); }
        }

        private async Task DumpAsync()
        {
            var d = SelectedDevice;
            if (d == null || _isBusy) return;
            try
            {
                SetBusy(true, "Читання EEPROM 0..255...");
                Log("=== EEPROM DUMP ===");
                var r = await _core.DumpAsync(d.Index, SelectedProfileOverride, _traceCheck.Checked);
                Log(r.Combined);
                if (r.ExitCode != 0) throw new InvalidOperationException(r.Combined);
                var m = Regex.Match(r.StdOut ?? "", @"Dump saved:\s*(.+)$", RegexOptions.Multiline);
                MessageBox.Show(m.Success ? "Дамп збережено:\n\n" + Path.Combine(_core.WorkDirectory, m.Groups[1].Value.Trim()) : "Дамп EEPROM збережено у папку програми в Документах.", "EEPROM", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { SetBusy(false, "Готово"); }
        }

        private async Task ResetAsync()
        {
            var d = SelectedDevice;
            if (d == null || _isBusy) return;
            try
            {
                SetBusy(true, "Формування плану скидання...");
                Log("=== RESET DRY RUN ===");
                var dry = await _core.ResetAsync(d.Index, SelectedProfileOverride, false, _traceCheck.Checked);
                Log(dry.Combined);
                if (dry.ExitCode != 0) throw new InvalidOperationException(dry.Combined);

                SetBusy(false, "Очікування підтвердження");
                string model = string.IsNullOrWhiteSpace(d.Model) ? "невідомий Epson" : d.Model;
                string profile = string.IsNullOrWhiteSpace(SelectedProfileOverride) ? (d.Profile ?? "auto") : SelectedProfileOverride;
                var msg = "Принтер: " + model + "\nПрофіль: " + profile +
                          "\n\nПрограма зараз створить резервний дамп EEPROM, запише значення скидання і перечитає записані комірки." +
                          "\n\nФІЗИЧНИЙ АБСОРБЕР МАЄ БУТИ ОБСЛУГОВАНИЙ АБО ЗАМІНЕНИЙ." +
                          "\n\nВиконати реальне скидання до 0%?";
                if (MessageBox.Show(msg, "Підтвердження запису EEPROM", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    _status.Text = "Скидання скасовано";
                    return;
                }

                if (_profileBox.SelectedIndex > 0 && !d.Supported)
                {
                    if (MessageBox.Show("Для цього принтера профіль вибрано ВРУЧНУ.\n\nЦе може записати неправильні EEPROM-адреси. Продовжити?", "Ручний профіль", MessageBoxButtons.YesNo, MessageBoxIcon.Stop, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                        return;
                }

                SetBusy(true, "Запис і перевірка EEPROM...");
                Log("=== RESET WRITE ===");
                var real = await _core.ResetAsync(d.Index, SelectedProfileOverride, true, _traceCheck.Checked);
                Log(real.Combined);
                if (real.ExitCode != 0) throw new InvalidOperationException(real.Combined);
                MessageBox.Show("Скидання виконано й перевірено.\n\nВимкни принтер приблизно на 10 секунд, увімкни його та натисни «Прочитати стан».", "Готово", MessageBoxButtons.OK, MessageBoxIcon.Information);
                _status.Text = "Скидання виконано";
            }
            catch (Exception ex) { ShowError(ex.Message); }
            finally { SetBusy(false, "Готово"); }
        }

        private void ShowInfo(PrinterInfo info)
        {
            if (!string.IsNullOrWhiteSpace(info.Model)) _modelValue.Text = info.Model;
            if (!string.IsNullOrWhiteSpace(info.Profile)) _profileValue.Text = info.Profile;
            if (!string.IsNullOrWhiteSpace(info.Commands)) _protocolValue.Text = info.Commands;
            _grid.Rows.Clear();
            double max = 0;
            foreach (var c in info.Counters)
            {
                _grid.Rows.Add(c.Name, c.Percent.ToString("0.00") + "%", c.Raw, c.Addresses);
                if (c.Percent > max) max = c.Percent;
            }
            if (info.Counters.Count > 0)
            {
                _overallPercent.Text = max.ToString("0") + "%";
                int value = (int)Math.Max(0, Math.Min(100, Math.Round(max)));
                _overallBar.Value = value;
                _supportValue.Text = "Читання працює";
                _supportValue.ForeColor = Good;
            }
            else
            {
                _overallPercent.Text = "—";
                _overallBar.Value = 0;
            }
        }

        private PrinterDevice SelectedDevice { get { return _printerBox.SelectedItem as PrinterDevice; } }
        private string SelectedProfileOverride { get { return _profileBox.SelectedIndex > 0 ? (_profileBox.SelectedItem as string) : null; } }

        private void SetBusy(bool busy, string text)
        {
            _isBusy = busy;
            _busy.Visible = busy;
            _status.Text = text;
            _refreshButton.Enabled = !busy;
            _printerBox.Enabled = !busy;
            _profileBox.Enabled = !busy;
            _traceCheck.Enabled = !busy;
            UpdateResetAvailability();
            Application.DoEvents();
        }

        private void ClearInfo()
        {
            _modelValue.Text = "—";
            _profileValue.Text = "—";
            _supportValue.Text = "—";
            _supportValue.ForeColor = Ink;
            _protocolValue.Text = "—";
            _overallPercent.Text = "—";
            _overallBar.Value = 0;
            _grid.Rows.Clear();
        }

        private void ToggleLog(TableLayoutPanel root)
        {
            bool show = root.RowStyles[4].Height < 50;
            root.RowStyles[4].SizeType = SizeType.Absolute;
            root.RowStyles[4].Height = show ? 180 : 0;
            _logButton.Text = show ? "Сховати журнал" : "Технічний журнал";
        }

        private void Log(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            if (InvokeRequired) { BeginInvoke(new Action<string>(Log), text); return; }
            _log.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text.TrimEnd() + Environment.NewLine);
            _log.SelectionStart = _log.TextLength;
            _log.ScrollToCaret();
        }

        private void ShowError(string message)
        {
            Log("ERROR: " + message);
            MessageBox.Show(message, "Помилка", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private void OpenWorkFolder()
        {
            try
            {
                Directory.CreateDirectory(_core.WorkDirectory);
                Process.Start(new ProcessStartInfo { FileName = _core.WorkDirectory, UseShellExecute = true });
            }
            catch (Exception ex) { ShowError(ex.Message); }
        }
    }
}