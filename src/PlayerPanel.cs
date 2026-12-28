using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using CancellationTokenSource = System.Threading.CancellationTokenSource;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace OBShadow
{
    // the preview page: video and scrub bar on the left, file details and actions on the right
    public sealed class PlayerPanel : Panel
    {
        private const int Inset = 24;
        private const int SideWidth = 280;
        private const int SideGap = 24;
        private const int RowGap = 12;
        private const int ControlHeight = Space.Control;
        private const int StripCount = 5;
        private const int StripGap = Space.SM;
        private const int ConfirmMs = 2500;
        private const string FileHint = "the video file";
        private const string HostLine = "Hosted by kappa.lol. There's no stated expiry, so delete it when you're done.";
        private const string IdleLine = "Public link, up to 100 MB. " + HostLine;
        private const string UploadLabel = "Upload to kappa.lol";
        private const string DeleteLabel = "Delete from kappa.lol";

        private readonly Context ctx;
        private readonly Uploader uploads;
        private readonly MediaCache cache;
        private readonly Func<bool> confirmUpload;
        private readonly Action closeOverlay;
        private readonly Action<bool> busyChanged;
        private readonly Action<bool> dialogChanged;

        private readonly Panel frame = new Panel { BackColor = Color.Black };
        private readonly IconButton playButton = new IconButton(Icons.Play) { Boxed = true };
        private readonly IconButton backButton = new IconButton(Icons.SkipBack) { Boxed = true };
        private readonly IconButton forwardButton = new IconButton(Icons.SkipForward) { Boxed = true };

        // editing: trim keeps part of a clip, delete sends it to the recycle bin
        private readonly Panel editRule = new Panel { BackColor = Theme.Border };
        private readonly Label editTitle = NewLabel(TypeSize.Body, Theme.Text);
        private readonly ActionButton trimButton = new ActionButton("Trim", Icons.Trim);
        private readonly ActionButton removeButton = new ActionButton("Delete", Icons.Delete);
        private readonly Label trimInfo = NewLabel(TypeSize.Body, Theme.Muted);
        private readonly ActionButton startButton = new ActionButton("Set start", null, false, "I");
        private readonly ActionButton endButton = new ActionButton("Set end", null, false, "O");
        private readonly ActionButton saveCopyButton = new ActionButton("Save as new clip", Icons.Save, true);
        private readonly ActionButton replaceButton = new ActionButton("Replace", Icons.Check);
        private readonly ActionButton stopEditButton = new ActionButton("Cancel", Icons.Cancel);
        private readonly ProgressLine editBar = new ProgressLine();
        private readonly Label editError = NewLabel(TypeSize.Body, Theme.ErrorText);
        private readonly System.Windows.Forms.Timer removeReset = new System.Windows.Forms.Timer { Interval = 3000 };
        private bool trimming;
        private bool saving;
        private bool confirmRemove;
        private CancellationTokenSource saveCancel;

        private const int SkipSeconds = 5;
        private readonly ProgressLine scrub = new ProgressLine { Interactive = true };
        private readonly Label clock = NewLabel(TypeSize.Body, Theme.Muted);
        private readonly ThumbStrip strip;
        private readonly Panel side = new Panel { BackColor = Theme.Background };

        private readonly Label nameLabel = new Label { Font = Ui.Strong(TypeSize.Title), ForeColor = Theme.Text, AutoEllipsis = true, UseMnemonic = false };
        private readonly Label fileLabel = NewLabel(TypeSize.Body, Theme.Muted);
        private readonly List<Label> keys = new List<Label>();
        private readonly List<Label> values = new List<Label>();
        private readonly ActionButton folderButton = new ActionButton("Show in folder", Icons.Folder);
        private readonly ActionButton copyButton = new ActionButton("Copy", Icons.Copy, false, FileHint);
        private readonly Panel rule = new Panel { BackColor = Theme.Border };

        private readonly Label uploadTitle = NewLabel(TypeSize.Body, Theme.Text);
        private readonly Label uploadRight = NewLabel(TypeSize.Body, Theme.Text);
        private readonly ProgressLine uploadBar = new ProgressLine();
        private readonly Label uploadDetail = NewLabel(TypeSize.Caption, Theme.Muted);
        private readonly Label uploadError = NewLabel(TypeSize.Body, Theme.ErrorText);
        private readonly TextBox linkBox = new TextBox
        {
            ReadOnly = true,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = Theme.Panel,
            ForeColor = Theme.Text,
            Font = Ui.Text(TypeSize.Body),
        };
        private readonly ActionButton uploadButton = new ActionButton(UploadLabel, Icons.Upload, true);
        private readonly ActionButton deleteButton = new ActionButton(DeleteLabel, Icons.Delete);
        private readonly ActionButton cancelButton = new ActionButton("Cancel upload", Icons.Cancel);
        private readonly Label uploadFine = NewLabel(TypeSize.Caption, Theme.Muted);

        private readonly Timer tick = new Timer { Interval = 200 };
        private readonly Timer copyReset = new Timer { Interval = ConfirmMs };

        private VideoHost video;
        private List<LibraryFile> files = new List<LibraryFile>();
        private LibraryFile file;
        private UploadState shownState;
        private bool showError;
        private bool showDelete;

        public event Action<LibraryFile> FilePicked;
        // a file was made, replaced or deleted: the gallery rescans and shows this path, or the folder if null
        public event Action<string> FilesChanged;

        public PlayerPanel(Context ctx, Uploader uploads, MediaCache cache, Func<bool> confirmUpload, Action closeOverlay, Action<bool> busyChanged, Action<bool> dialogChanged)
        {
            this.ctx = ctx;
            this.uploads = uploads;
            this.cache = cache;
            this.confirmUpload = confirmUpload;
            this.closeOverlay = closeOverlay;
            this.busyChanged = busyChanged;
            this.dialogChanged = dialogChanged;
            BackColor = Theme.Background;

            strip = new ThumbStrip(cache, StripCount);
            strip.Picked += picked =>
            {
                if (!saving)
                {
                    FilePicked?.Invoke(picked);
                }
            };

            playButton.Click += (_, __) => Toggle();
            backButton.Click += (_, __) => Skip(-SkipSeconds);
            forwardButton.Click += (_, __) => Skip(SkipSeconds);
            scrub.TrimChanged += (_, __) => UpdateTrimInfo();
            scrub.Seeking += value =>
            {
                if (video != null)
                {
                    video.Position = TimeSpan.FromTicks((long)(video.Length.Ticks * value));
                    UpdateClock();
                }
            };

            Controls.Add(frame);
            Controls.Add(playButton);
            Controls.Add(backButton);
            Controls.Add(forwardButton);
            Controls.Add(scrub);
            Controls.Add(clock);
            Controls.Add(strip);
            Controls.Add(side);

            clock.TextAlign = ContentAlignment.MiddleRight;
            uploadRight.TextAlign = ContentAlignment.MiddleRight;
            side.Controls.Add(nameLabel);
            side.Controls.Add(fileLabel);
            foreach (string key in new[] { "Modified", "Size", "Length", "Video" })
            {
                Label left = NewLabel(TypeSize.Body, Theme.Muted);
                left.Text = key;
                Label right = NewLabel(TypeSize.Body, Theme.Text);
                right.TextAlign = ContentAlignment.TopRight;
                keys.Add(left);
                values.Add(right);
                side.Controls.Add(left);
                side.Controls.Add(right);
            }
            uploadTitle.Font = Ui.Strong(TypeSize.Heading);
            editTitle.Font = Ui.Strong(TypeSize.Heading);
            editTitle.Text = "Edit";
            side.Controls.AddRange(new Control[]
            {
                editTitle, trimButton, removeButton, trimInfo, startButton, endButton, saveCopyButton, replaceButton, stopEditButton, editBar, editError, editRule,
            });
            trimButton.Click += (_, __) => StartTrim();
            removeButton.Click += (_, __) => RemoveClicked();
            startButton.Click += (_, __) => SetTrimPoint(true);
            endButton.Click += (_, __) => SetTrimPoint(false);
            saveCopyButton.Click += (_, __) => SaveTrim(false);
            replaceButton.Click += (_, __) => SaveTrim(true);
            stopEditButton.Click += (_, __) => StopTrim();
            removeReset.Tick += (_, __) =>
            {
                removeReset.Stop();
                confirmRemove = false;
                removeButton.Label = "Delete";
            };
            side.Controls.AddRange(new Control[]
            {
                folderButton, copyButton, rule, uploadTitle, uploadRight, uploadBar, uploadDetail, uploadError, linkBox, uploadButton, deleteButton, cancelButton, uploadFine,
            });

            folderButton.Click += (_, __) => ShowInFolder();
            copyButton.Click += (_, __) => CopyFile();
            uploadButton.Click += (_, __) => UploadClicked();
            cancelButton.Click += (_, __) => uploads.Cancel(file.Path);
            deleteButton.Click += (_, __) =>
            {
                uploads.Delete(file.Path);
                UpdateUpload();
            };

            tick.Tick += (_, __) => OnTick();
            copyReset.Tick += (_, __) =>
            {
                copyReset.Stop();
                copyButton.Hint = FileHint;
                UpdateUpload();
            };
            cache.Updated += UpdateDetails;
            uploads.Changed += OnUploadChanged;
        }

        public void Open(List<LibraryFile> files, LibraryFile file, string title)
        {
            this.files = files;
            this.file = file;
            open = true;

            if (video == null)
            {
                video = new VideoHost { Dock = DockStyle.Fill };
                video.Clicked += OnVideoClicked;
                video.Finished += UpdatePlayState;
                video.Opened += UpdateClock;
                video.KeyPressed += OnVideoKey;
                frame.Padding = new Padding(1);
                frame.Controls.Add(video);
            }

            video.Load(file.Path);
            scrub.Value = 0;
            EndEditing();
            copyReset.Stop();
            copyButton.Hint = FileHint;
            strip.Set(files, file);
            nameLabel.Text = title;
            fileLabel.Text = file.Name;
            UpdateDetails();
            UpdatePlayState();
            UpdateClock();
            UpdateUpload();
            LayoutAll();
            tick.Start();
        }

        public void Toggle()
        {
            if (video == null)
            {
                return;
            }
            video.Toggle();
            UpdatePlayState();
        }

        // a save that's running carries on, but once the player is left it no longer touches what's on screen
        private bool open;

        public void Unload()
        {
            open = false;
            tick.Stop();
            video?.Unload();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            LayoutAll();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                saveCancel?.Cancel();
                removeReset.Dispose();
                tick.Dispose();
                copyReset.Dispose();
                cache.Updated -= UpdateDetails;
                uploads.Changed -= OnUploadChanged;
                video?.Unload();
            }
            base.Dispose(disposing);
        }

        private static Label NewLabel(float size, Color color)
        {
            return new Label { Font = Ui.Text(size), ForeColor = color, BackColor = Theme.Background, TextAlign = ContentAlignment.TopLeft, UseMnemonic = false };
        }

        private void LayoutAll()
        {
            int margin = Ui.S(Inset);
            int gap = Ui.S(RowGap);
            int controls = Ui.S(ControlHeight);
            int stripGap = Ui.S(StripGap);
            int width = Math.Max(Ui.S(200), Width - margin * 2 - Ui.S(SideWidth) - Ui.S(SideGap));

            // ultrawide monitors would make the video taller than the window, so width gives way
            int available = Height - margin * 2 - controls - gap * 2;
            int StripHeight(int w) => (w - stripGap * (StripCount - 1)) / StripCount * 9 / 16;
            if (width * 9 / 16 + StripHeight(width) > available)
            {
                width = (int)((available + stripGap * 0.45) * 16 / 9 / 1.2);
            }
            int videoHeight = width * 9 / 16;

            frame.SetBounds(margin, margin, width, videoHeight);
            int y = frame.Bottom + gap;
            backButton.SetBounds(margin, y, controls, controls);
            playButton.SetBounds(backButton.Right + Ui.S(Space.SM), y, controls, controls);
            forwardButton.SetBounds(playButton.Right + Ui.S(Space.SM), y, controls, controls);
            int clockWidth = Ui.S(110);
            clock.SetBounds(margin + width - clockWidth, y, clockWidth, controls);
            scrub.SetBounds(forwardButton.Right + gap, y, margin + width - clockWidth - gap - forwardButton.Right - gap, controls);
            y += controls + gap;
            strip.SetBounds(margin, y, width, StripHeight(width));
            strip.Gap = stripGap;

            side.SetBounds(margin + width + Ui.S(SideGap), margin, Ui.S(SideWidth), Height - margin * 2);
            LayoutSide();
        }

        private void LayoutSide()
        {
            int width = side.Width;
            int y = 0;
            // 4px steps: tight inside a group, 16 between groups
            nameLabel.SetBounds(0, y, width, Ui.S(28));
            y += Ui.S(28 + Space.XS);
            int fileHeight = TextRenderer.MeasureText(fileLabel.Text, fileLabel.Font, new Size(width, 0), TextFormatFlags.WordBreak).Height;
            fileLabel.SetBounds(0, y, width, fileHeight + 2);
            y += fileHeight + Ui.S(Space.LG);

            for (int i = 0; i < keys.Count; i++)
            {
                keys[i].SetBounds(0, y, Ui.S(90), Ui.S(20));
                values[i].SetBounds(Ui.S(90), y, width - Ui.S(90), Ui.S(20));
                y += Ui.S(24);
            }
            y += Ui.S(Space.MD);

            int button = Ui.S(Space.Control);
            folderButton.SetBounds(0, y, width, button);
            y += button + Ui.S(Space.SM);
            copyButton.SetBounds(0, y, width, button);
            y += button + Ui.S(Space.LG);
            editRule.SetBounds(0, y, width, 1);
            y += Ui.S(Space.LG);

            int half = (width - Ui.S(Space.SM)) / 2;
            editTitle.SetBounds(0, y, Ui.S(80), Ui.S(22));
            trimInfo.SetBounds(Ui.S(80), y, width - Ui.S(80), Ui.S(22));
            y += Ui.S(28);
            foreach (Control control in new Control[] { trimButton, removeButton, startButton, endButton, saveCopyButton, replaceButton, stopEditButton, editBar, editError })
            {
                control.Visible = false;
            }
            trimInfo.Visible = trimming;
            if (!trimming)
            {
                trimButton.SetBounds(0, y, half, button);
                removeButton.SetBounds(width - half, y, half, button);
                trimButton.Visible = removeButton.Visible = true;
                y += button + Ui.S(Space.SM);
            }
            else
            {
                startButton.SetBounds(0, y, half, button);
                endButton.SetBounds(width - half, y, half, button);
                y += button + Ui.S(Space.SM);
                saveCopyButton.SetBounds(0, y, width, button);
                y += button + Ui.S(Space.SM);
                replaceButton.SetBounds(0, y, half, button);
                stopEditButton.SetBounds(width - half, y, half, button);
                y += button + Ui.S(Space.SM);
                startButton.Visible = endButton.Visible = saveCopyButton.Visible = replaceButton.Visible = stopEditButton.Visible = true;
                startButton.Enabled = endButton.Enabled = saveCopyButton.Enabled = !saving;
                replaceButton.Enabled = !saving && !singleTrackOnly;
                stopEditButton.Label = saving ? "Stop" : "Cancel";
                if (saving)
                {
                    editBar.SetBounds(0, y, width, Ui.S(12));
                    editBar.Visible = true;
                    y += Ui.S(12 + Space.SM);
                }
            }
            if (!string.IsNullOrEmpty(editError.Text))
            {
                int errorHeight = TextRenderer.MeasureText(editError.Text, editError.Font, new Size(width, 0), TextFormatFlags.WordBreak).Height;
                editError.SetBounds(0, y, width, errorHeight + 2);
                editError.Visible = true;
                y += errorHeight + Ui.S(Space.SM);
            }
            y += Ui.S(Space.SM);
            rule.SetBounds(0, y, width, 1);
            y += Ui.S(Space.LG);

            // there's no room for both, and uploading half an edit makes no sense
            foreach (Control control in new Control[] { uploadTitle, uploadRight, uploadBar, uploadDetail, uploadError, linkBox, uploadButton, deleteButton, cancelButton, uploadFine })
            {
                if (trimming)
                {
                    control.SetBounds(0, -1000, 1, 1);
                }
            }
            rule.Visible = !trimming;
            if (trimming)
            {
                return;
            }

            // visible reads false while the page is hidden, so this goes off the state instead
            bool uploading = shownState == UploadState.Uploading;
            bool hasLink = shownState == UploadState.Done || shownState == UploadState.Deleting;
            if (uploading || hasLink)
            {
                uploadTitle.SetBounds(0, y, Ui.S(170), Ui.S(22));
                uploadRight.SetBounds(Ui.S(170), y, width - Ui.S(170), Ui.S(22));
                y += Ui.S(28);
            }
            if (uploading)
            {
                uploadBar.SetBounds(0, y, width, Ui.S(12));
                y += Ui.S(12 + Space.SM);
                uploadDetail.SetBounds(0, y, width, Ui.S(20));
                y += Ui.S(24);
            }
            if (hasLink)
            {
                linkBox.SetBounds(0, y, width, Ui.S(30));
                y += linkBox.Height + Ui.S(Space.SM);
            }
            if (showError)
            {
                int height = TextRenderer.MeasureText(uploadError.Text, uploadError.Font, new Size(width, 0), TextFormatFlags.WordBreak).Height;
                uploadError.SetBounds(0, y, width, height + 2);
                y += height + Ui.S(Space.SM);
            }
            // every button here is the same height, so none of them looks less clickable
            if (uploading)
            {
                cancelButton.SetBounds(0, y, width, button);
            }
            else
            {
                uploadButton.SetBounds(0, y, width, button);
            }
            y += button + Ui.S(Space.SM);
            if (showDelete)
            {
                deleteButton.SetBounds(0, y, width, button);
                y += button + Ui.S(Space.SM);
            }
            int fineHeight = TextRenderer.MeasureText(uploadFine.Text, uploadFine.Font, new Size(width, 0), TextFormatFlags.WordBreak).Height;
            uploadFine.SetBounds(0, y, width, fineHeight + 2);
        }

        private void UpdateDetails()
        {
            if (file == null)
            {
                return;
            }
            MediaInfo info = cache.Get(file.Path);
            values[0].Text = Library.When(file.Modified);
            values[1].Text = Library.SizeText(file.Size);
            values[2].Text = info?.Length != null ? Library.LengthText(info.Length.Value) : "-";
            values[3].Text = info?.VideoText() ?? "-";
            strip.Invalidate();
        }

        private void OnTick()
        {
            if (video == null)
            {
                return;
            }
            if (!scrub.Dragging && video.Length > TimeSpan.Zero)
            {
                scrub.Value = (double)video.Position.Ticks / video.Length.Ticks;
                // while trimming, play loops over the part that's kept, so it can be checked before saving
                if (trimming && video.Playing && scrub.Value >= scrub.TrimEnd)
                {
                    video.Position = At(scrub.TrimStart);
                }
            }
            UpdateClock();
        }

        private void UpdateClock()
        {
            if (video == null)
            {
                return;
            }
            string text = Library.LengthText(video.Position) + " / " + Library.LengthText(video.Length);
            if (clock.Text != text)
            {
                clock.Text = text;
            }
        }

        private void UpdatePlayState()
        {
            playButton.Icon = video != null && video.Playing ? Icons.Pause : Icons.Play;
        }

        private void OnVideoClicked()
        {
            if (video.HasFailed)
            {
                // it can fail because the file got deleted, and then there's nothing to open either
                if (File.Exists(file.Path))
                {
                    Process.Start(new ProcessStartInfo(file.Path) { UseShellExecute = true })?.Dispose();
                    closeOverlay();
                }
                return;
            }
            Toggle();
        }

        private void OnVideoKey(System.Windows.Input.Key key)
        {
            if (key == System.Windows.Input.Key.Escape)
            {
                if (!saving)
                {
                    closeOverlay();
                }
                return;
            }
            HandleKey((Keys)System.Windows.Input.KeyInterop.VirtualKeyFromKey(key));
        }

        // space plays, left and right skip 5 seconds, i and o set the trim's start and end
        public bool HandleKey(Keys key)
        {
            if (video == null || file == null)
            {
                return false;
            }
            switch (key)
            {
                case Keys.Space:
                    Toggle();
                    return true;
                case Keys.Left:
                    Skip(-SkipSeconds);
                    return true;
                case Keys.Right:
                    Skip(SkipSeconds);
                    return true;
                case Keys.I:
                case Keys.O:
                    if (!trimming)
                    {
                        StartTrim();
                    }
                    SetTrimPoint(key == Keys.I);
                    return true;
                default:
                    return false;
            }
        }

        private TimeSpan At(double fraction)
        {
            return TimeSpan.FromTicks((long)(video.Length.Ticks * fraction));
        }

        private void Skip(int seconds)
        {
            if (video == null || video.Length <= TimeSpan.Zero)
            {
                return;
            }
            TimeSpan next = video.Position + TimeSpan.FromSeconds(seconds);
            video.Position = next < TimeSpan.Zero ? TimeSpan.Zero : next > video.Length ? video.Length : next;
            scrub.Value = (double)video.Position.Ticks / video.Length.Ticks;
            UpdateClock();
        }

        private void StartTrim()
        {
            if (saving || video == null || video.HasFailed || video.Length <= TimeSpan.Zero)
            {
                return;
            }
            trimming = true;
            singleTrackOnly = false;
            editError.Text = "";
            replaceButton.Enabled = true;
            scrub.SetTrim(0, 1);
            scrub.TrimVisible = true;
            UpdateTrimInfo();
            LayoutSide();
            CheckAudioTracks(file);
        }

        // a trimmed copy keeps only the first audio track, so a clip with separate tracks can't be replaced by one
        private async void CheckAudioTracks(LibraryFile checking)
        {
            int tracks = await ClipEditor.AudioTrackCountAsync(checking.Path);
            if (IsDisposed || !open || file != checking || !trimming)
            {
                return;
            }
            singleTrackOnly = tracks > 1;
            if (tracks <= 1)
            {
                return;
            }
            replaceButton.Enabled = false;
            editError.Text = "This clip has " + tracks + " audio tracks. A trimmed copy keeps only the mixed one, so Replace is off.";
            LayoutSide();
        }

        private bool singleTrackOnly;

        private void SetTrimPoint(bool start)
        {
            if (!trimming || saving)
            {
                return;
            }
            double at = scrub.Value;
            scrub.SetTrim(start ? at : scrub.TrimStart, start ? scrub.TrimEnd : at);
            UpdateTrimInfo();
        }

        private void UpdateTrimInfo()
        {
            if (video == null || video.Length <= TimeSpan.Zero)
            {
                return;
            }
            trimInfo.TextAlign = ContentAlignment.MiddleRight;
            trimInfo.Text = Library.LengthText(At(scrub.TrimStart)) + " to " + Library.LengthText(At(scrub.TrimEnd))
                + "  (" + Library.LengthText(At(scrub.TrimEnd) - At(scrub.TrimStart)) + ")";
        }

        private void StopTrim()
        {
            if (saving)
            {
                saveCancel?.Cancel();
                return;
            }
            EndEditing();
            LayoutSide();
        }

        private void EndEditing()
        {
            trimming = false;
            scrub.TrimVisible = false;
            editError.Text = "";
            confirmRemove = false;
            removeButton.Label = "Delete";
        }

        // a copy goes next to the original. replace keeps the original in the recycle bin, so it can be undone
        private async void SaveTrim(bool replace)
        {
            if (saving || video == null || file == null)
            {
                return;
            }
            TimeSpan start = At(scrub.TrimStart);
            TimeSpan end = At(scrub.TrimEnd);
            if (end - start < TimeSpan.FromSeconds(1))
            {
                editError.Text = "Keep at least one second.";
                LayoutSide();
                return;
            }
            if (start <= TimeSpan.FromMilliseconds(100) && end >= video.Length - TimeSpan.FromMilliseconds(100))
            {
                editError.Text = "Move a handle first: the whole clip is still selected.";
                LayoutSide();
                return;
            }

            LibraryFile editing = file;
            string source = editing.Path;
            string folder = Path.GetDirectoryName(source);
            string name = Path.GetFileNameWithoutExtension(source);
            string target = Path.Combine(folder, name + (replace ? " (editing)" : " (trimmed)") + ".mp4");
            saving = true;
            // the overlay stays open while this runs, closing it would throw the export away
            busyChanged(true);
            editError.Text = "";
            editBar.Value = 0;
            if (video.Playing)
            {
                Toggle();
            }
            LayoutSide();
            saveCancel = new CancellationTokenSource();
            string show = null;
            string problem = null;
            try
            {
                string made = await ClipEditor.TrimAsync(source, start, end, target, new Progress<double>(p => editBar.Value = p), saveCancel.Token);
                show = made;
                if (replace && !IsDisposed && open && file == editing)
                {
                    problem = await ReplaceOriginal(source, made);
                    if (problem == null)
                    {
                        show = source.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase) ? source : replacedPath;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception e)
            {
                ctx.Log("Trim failed: " + e);
                problem = e is SetupException ? e.Message : "Couldn't save the edit: " + e.Message;
            }
            finally
            {
                saving = false;
                saveCancel.Dispose();
                saveCancel = null;
                busyChanged(false);
            }
            if (IsDisposed || !open || file != editing)
            {
                // another clip is open now; the gallery still picks up the new file on its next look
                return;
            }
            if (show != null)
            {
                if (problem == null)
                {
                    EndEditing();
                }
                else
                {
                    editError.Text = problem;
                }
                cache.Forget(show);
                FilesChanged?.Invoke(show);
            }
            else
            {
                editError.Text = problem ?? "";
                LayoutSide();
            }
        }

        private string replacedPath;

        // the original goes to the recycle bin and the trimmed copy takes its name. null when that worked
        private async Task<string> ReplaceOriginal(string source, string made)
        {
            video.Unload();
            // the player lets go of the file a moment after it's told to
            Exception last = null;
            for (int i = 0; i < 10; i++)
            {
                try
                {
                    Recycle(source);
                    last = null;
                    break;
                }
                catch (OperationCanceledException)
                {
                    last = null;
                    video.Load(source);
                    return "The original was kept, so the trimmed copy is saved as " + Path.GetFileName(made) + ".";
                }
                catch (IOException e)
                {
                    last = e;
                    await Task.Delay(300);
                }
            }
            if (last != null)
            {
                ctx.Log("Replace failed: " + last);
                video.Load(source);
                return "Couldn't replace the original (" + last.Message + "). The trimmed copy is saved as " + Path.GetFileName(made) + ".";
            }
            // an mkv original becomes an mp4, without ever touching another clip that has that name
            string final = source.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)
                ? source
                : ClipEditor.UniquePath(Path.ChangeExtension(source, ".mp4"));
            try
            {
                File.Move(made, final);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                ctx.Log("Replace move failed: " + e);
                return "The original is in the Recycle Bin, and the trimmed copy is saved as " + Path.GetFileName(made) + ".";
            }
            replacedPath = final;
            cache.Forget(final);
            // a link made from the old clip shows the untrimmed version, so it no longer belongs to this file
            uploads.Forget(source);
            return null;
        }

        // hidden over a game while a save finishes: nothing keeps playing behind it
        public void PauseVideo()
        {
            if (video != null && video.Playing)
            {
                video.Pause();
                UpdatePlayState();
            }
        }

        // on a drive without a recycle bin windows asks first, and the overlay must stay open under that question
        private void Recycle(string path)
        {
            dialogChanged(true);
            try
            {
                RecycleBin.Send(path, Handle);
            }
            finally
            {
                dialogChanged(false);
            }
        }

        // a second click within 3 seconds deletes, so one stray click can't. it goes to the recycle bin
        private void RemoveClicked()
        {
            if (saving || file == null)
            {
                return;
            }
            UploadJob upload = uploads.Get(file.Path);
            if (!confirmRemove)
            {
                confirmRemove = true;
                removeButton.Label = upload != null && upload.State == UploadState.Done ? "Sure? Link too" : "Sure?";
                removeReset.Stop();
                removeReset.Start();
                return;
            }
            removeReset.Stop();
            confirmRemove = false;
            removeButton.Label = "Delete";
            int index = files.FindIndex(f => f.Path == file.Path);
            LibraryFile neighbour = index >= 0 && index + 1 < files.Count ? files[index + 1] : index > 0 ? files[index - 1] : null;
            string path = file.Path;
            video.Unload();
            try
            {
                Recycle(path);
            }
            catch (OperationCanceledException)
            {
                video.Load(path);
                LayoutSide();
                return;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                editError.Text = "Couldn't delete it: " + e.Message;
                video.Load(path);
                LayoutSide();
                return;
            }
            // an upload in progress stops, and a finished one's public link is taken down with the clip
            uploads.Cancel(path);
            uploads.Delete(path);
            uploads.Forget(path);
            FilesChanged?.Invoke(neighbour?.Path);
        }

        private void ShowInFolder()
        {
            Process.Start("explorer.exe", "/select,\"" + file.Path + "\"")?.Dispose();
            closeOverlay();
        }

        private void CopyFile()
        {
            if (TryCopy(() => Clipboard.SetFileDropList(new StringCollection { file.Path })))
            {
                copyButton.Hint = "copied, paste it anywhere";
                copyReset.Stop();
                copyReset.Start();
            }
        }

        private static bool TryCopy(Action copy)
        {
            try
            {
                copy();
                return true;
            }
            catch (ExternalException)
            {
                return false;
            }
        }

        private void UploadClicked()
        {
            UploadJob job = uploads.Get(file.Path);
            if (job != null && job.State == UploadState.Deleting)
            {
                return;
            }
            if (job != null && job.State == UploadState.Done)
            {
                if (TryCopy(() => Clipboard.SetText(job.Link)))
                {
                    uploadButton.Label = "Link copied";
                    copyReset.Stop();
                    copyReset.Start();
                }
                return;
            }
            if (!Settings.Load(ctx).KappaNoticeSeen)
            {
                if (!confirmUpload())
                {
                    return;
                }
                Settings settings = Settings.Load(ctx);
                settings.KappaNoticeSeen = true;
                settings.Save(ctx);
            }
            uploads.Start(file.Path, file.Size);
            UpdateUpload();
        }

        private void OnUploadChanged(UploadJob job)
        {
            if (file != null && job.Path == file.Path)
            {
                UpdateUpload();
            }
        }


        private void UpdateUpload()
        {
            UploadJob job = uploads.Get(file.Path);
            UploadState state = job?.State ?? UploadState.Idle;
            bool tooBig = file.Size > Uploader.MaxBytes;
            bool hasLink = state == UploadState.Done || state == UploadState.Deleting;
            shownState = state;
            showError = !string.IsNullOrEmpty(job?.Error) && (hasLink || state == UploadState.Failed);
            showDelete = hasLink && !string.IsNullOrEmpty(job.Key);

            uploadTitle.Visible = state == UploadState.Uploading || hasLink;
            uploadRight.Visible = uploadTitle.Visible;
            uploadBar.Visible = state == UploadState.Uploading;
            uploadDetail.Visible = state == UploadState.Uploading;
            uploadError.Visible = showError;
            linkBox.Visible = hasLink;
            uploadButton.Visible = state != UploadState.Uploading;
            deleteButton.Visible = showDelete;
            deleteButton.Enabled = state == UploadState.Done;
            deleteButton.Label = state == UploadState.Deleting ? "Deleting..." : DeleteLabel;
            cancelButton.Visible = state == UploadState.Uploading;
            uploadButton.Enabled = state == UploadState.Done || (!tooBig && state != UploadState.Deleting);
            uploadFine.Text = tooBig && state == UploadState.Idle ? "This file is too big, kappa.lol only takes up to 100 MB." : hasLink ? HostLine : IdleLine;
            uploadError.Text = job?.Error ?? "";

            switch (state)
            {
                case UploadState.Uploading:
                    int percent = job.Total > 0 ? (int)(job.Sent * 100 / job.Total) : 0;
                    uploadTitle.Text = "Uploading to kappa.lol";
                    uploadRight.Text = percent + "%";
                    uploadBar.Value = percent / 100.0;
                    uploadDetail.Text = Library.SizeText(job.Sent) + " of " + Library.SizeText(job.Total);
                    break;
                case UploadState.Done:
                case UploadState.Deleting:
                    uploadTitle.Text = "Link ready";
                    uploadRight.Text = "";
                    linkBox.Text = job.Link;
                    SetUploadButton("Copy link", Icons.Link);
                    break;
                case UploadState.Failed:
                    SetUploadButton("Retry", Icons.Retry);
                    break;
                default:
                    SetUploadButton(UploadLabel, Icons.Upload);
                    break;
            }
            LayoutSide();
        }

        private void SetUploadButton(string label, string icon)
        {
            uploadButton.Label = label;
            uploadButton.SetIcon(icon);
        }
    }

    // the row of neighbouring clips under the video
    public sealed class ThumbStrip : PaintedControl
    {
        private readonly MediaCache cache;
        private readonly int slots;
        private List<LibraryFile> files = new List<LibraryFile>();
        private LibraryFile current;
        private int first;
        private int hover = -1;

        public event Action<LibraryFile> Picked;

        public int Gap { get; set; }

        public ThumbStrip(MediaCache cache, int slots)
        {
            this.cache = cache;
            this.slots = slots;
        }

        public void Set(List<LibraryFile> files, LibraryFile current)
        {
            this.files = files;
            this.current = current;
            int index = files.FindIndex(file => file.Path == current.Path);
            first = Math.Max(0, Math.Min(index - slots / 2, files.Count - slots));
            Invalidate();
        }

        private Rectangle Slot(int position)
        {
            int width = (Width - Gap * (slots - 1)) / slots;
            return new Rectangle(position * (width + Gap), 0, width, Height - 1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            for (int i = 0; i < slots && first + i < files.Count; i++)
            {
                LibraryFile file = files[first + i];
                bool selected = current != null && file.Path == current.Path;
                Color border = selected || i == hover ? Theme.Accent : Theme.Border;
                VideoThumb.Draw(graphics, Slot(i), cache.Get(file.Path), border, selected ? Ui.S(2) : 1F, Radius.Cover, Space.XS, 11);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int found = -1;
            for (int i = 0; i < slots && first + i < files.Count; i++)
            {
                if (Slot(i).Contains(e.Location))
                {
                    found = i;
                }
            }
            Change(ref hover, found);
            Cursor = found >= 0 ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            base.OnMouseLeave(e);
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (hover >= 0 && first + hover < files.Count)
            {
                Picked?.Invoke(files[first + hover]);
            }
        }
    }
}
