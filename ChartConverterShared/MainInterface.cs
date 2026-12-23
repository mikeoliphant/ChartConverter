using System;
using System.IO;
using UILayout;

namespace ChartConverter
{
    public class MainInterface : VerticalStack
    {
        const float Spacing = 8;

        const int MaxPathLength = 1024;
        const int MaxProblemsShown = 8;

        // Longer paths and messages are cut
        const float ProblemWidth = 760;

        readonly string saveFile;
        readonly ConvertOptions convertOptions;

        ActionButton convertButton;
        FittedTextBlock statusText;
        FittedTextBlock detailText;
        TextButton problemsButton;
        TextBox outputPathBox;

        // The one running, or the last one (null before the first)
        SongConversion conversion;

        // The question about closing while converting is open
        bool askingToClose;

        bool closeWhenStopped;

        public MainInterface()
        {
            HorizontalAlignment = EHorizontalAlignment.Stretch;
            VerticalAlignment = EVerticalAlignment.Stretch;
            Padding = new LayoutPadding(12);
            ChildSpacing = Spacing;
            BackgroundColor = Layout.Current.Theme.Background;

            string saveFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ChartConverter");
            saveFile = Path.Combine(saveFolder, "Options.xml");

            try
            {
                Directory.CreateDirectory(saveFolder);

                convertOptions = ConvertOptions.Load(saveFile);
            }
            catch { }

            convertOptions ??= DefaultOptions();

            Children.Add(ConvertSection());
            Children.Add(OutputSection());

            TabPanel tabPanel = new TabPanel();
            Children.Add(tabPanel);

            tabPanel.AddTab("Rocksmith", RocksmithTab());
            tabPanel.AddTab("Rock Band", RockBandTab());

            Update();
        }

        /// <summary>The window can close: it was asked for, and the conversion it waited for has stopped.</summary>
        public bool CloseWanted { get; private set; }

        static ConvertOptions DefaultOptions()
        {
            ConvertOptions options = new ConvertOptions();

            // Where Rocksmith usually is, if it's there
            string rocksmithFolder = @"C:\Program Files (x86)\Steam\steamapps\common\Rocksmith2014";

            string songsFile = Path.Combine(rocksmithFolder, "songs.psarc");
            string dlcFolder = Path.Combine(rocksmithFolder, "dlc");

            if (File.Exists(songsFile))
                options.PsarcFiles.Add(songsFile);

            if (Directory.Exists(dlcFolder))
                options.PsarcFolders.Add(dlcFolder);

            return options;
        }

        UIElement ConvertSection()
        {
            HorizontalStack stack = new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 12
            };

            stack.Children.Add(convertButton = new ActionButton("Convert", "Stop")
            {
                // The same width for both texts
                DesiredWidth = 130,
                // Room for both lines beside it, so nothing moves when the second one shows
                DesiredHeight = Layout.Current.Theme.Font.TextHeight + Layout.Current.Theme.SmallFont.TextHeight + 12,
                VerticalAlignment = EVerticalAlignment.Stretch,
                ClickAction = ConvertClicked
            });

            VerticalStack statusStack = new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
                ChildSpacing = 4
            };
            stack.Children.Add(statusStack);

            statusStack.Children.Add(statusText = new FittedTextBlock()
            {
                RequestTextWidth = false,
                HorizontalAlignment = EHorizontalAlignment.Stretch
            });

            statusStack.Children.Add(detailText = new FittedTextBlock()
            {
                TextFont = Layout.Current.Theme.SmallFont,
                TextColor = Layout.Current.Theme.MutedText,
                RequestTextWidth = false,
                HorizontalAlignment = EHorizontalAlignment.Stretch
            });

            stack.Children.Add(problemsButton = new TextButton("Show Problems")
            {
                Visible = false,
                ClickAction = ShowProblems
            });

            stack.Children.Add(new TextButton("About")
            {
                ClickAction = delegate { Layout.Current.ShowPopup(new AboutDialog(), closeOnOutsideClick: false, dimBehind: true); }
            });

            return new Section(stack);
        }

        UIElement OutputSection()
        {
            HorizontalStack stack = new HorizontalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 10
            };

            stack.Children.Add(new TextBlock("Song output folder:") { VerticalAlignment = EVerticalAlignment.Center });

            stack.Children.Add(outputPathBox = new TextBox(MaxPathLength)
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                VerticalAlignment = EVerticalAlignment.Center,
                Prompt = "(none)",
                EnterAction = SaveOptions
            });

            outputPathBox.SetText(convertOptions.SongOutputPath);

            stack.Children.Add(new ImageButton(Icons.Folder)
            {
                ToolTip = "Select Folder",
                VerticalAlignment = EVerticalAlignment.Stretch,
                ClickAction = SelectOutputFolder
            });

            stack.Children.Add(new TextButton("Open Folder")
            {
                VerticalAlignment = EVerticalAlignment.Stretch,
                ClickAction = OpenOutputFolder
            });

            return new Section(stack);
        }

        UIElement RocksmithTab()
        {
            VerticalStack stack = TabStack();

            stack.Children.Add(YesNoRow("Convert Rocksmith songs:", convertOptions.ConvertPsarc, isOn => convertOptions.ConvertPsarc = isOn));

            stack.Children.Add(new PathList("Psarc files", convertOptions.PsarcFiles, "Psarc Files", "psarc", ListChanged));
            stack.Children.Add(new PathList("Psarc folders", convertOptions.PsarcFolders, null, null, ListChanged));

            stack.Children.Add(new TextButton("Convert One Folder")
            {
                ToolTip = "Convert the psarc files in a folder now, without adding it to the list",
                ClickAction = ConvertOneFolder
            });

            return stack;
        }

        UIElement RockBandTab()
        {
            VerticalStack stack = TabStack();

            stack.Children.Add(YesNoRow("Convert Rock Band songs:", convertOptions.ConvertRockBand, isOn => convertOptions.ConvertRockBand = isOn));

            HorizontalStack copyRow = YesNoRow("Copy audio:", convertOptions.CopyRockBandAudio, isOn => convertOptions.CopyRockBandAudio = isOn);
            copyRow.ToolTip = "No: the converted songs use the audio where it is now";
            stack.Children.Add(copyRow);

            stack.Children.Add(new PathList("Rock Band folders", convertOptions.RockBandFolders, null, null, ListChanged));

            return stack;
        }

        static VerticalStack TabStack()
        {
            return new VerticalStack()
            {
                HorizontalAlignment = EHorizontalAlignment.Stretch,
                ChildSpacing = 16
            };
        }

        HorizontalStack YesNoRow(string label, bool isOn, Action<bool> setAction)
        {
            HorizontalStack row = new HorizontalStack() { ChildSpacing = 10 };

            row.Children.Add(new TextBlock(label) { VerticalAlignment = EVerticalAlignment.Center });

            TextToggleButton button = new TextToggleButton("Yes", "No");

            button.SetPressed(isOn);

            button.PressAction = delegate
            {
                setAction(button.IsPressed);

                SaveOptions();
            };

            row.Children.Add(button);

            return row;
        }

        /// <summary>Saves the options, with the output folder as it's typed, entered or not.</summary>
        public void SaveOptions()
        {
            convertOptions.SongOutputPath = OutputPath;

            try
            {
                convertOptions.Save(saveFile);
            }
            catch (Exception ex)
            {
                Console.WriteLine("Couldn't save the options: " + ex);
            }
        }

        // Without the quotes a path has when it's copied with Windows' "Copy as path"
        string OutputPath => outputPathBox.GetText().Trim().Trim('"');

        void ListChanged()
        {
            UpdateContentLayout();

            SaveOptions();
        }

        void SelectOutputFolder()
        {
            string path = Layout.Current.GetFolder(Directory.Exists(OutputPath) ? OutputPath : null);

            if (string.IsNullOrEmpty(path))
                return;

            outputPathBox.SetText(path);

            SaveOptions();
        }

        void OpenOutputFolder()
        {
            if (Directory.Exists(OutputPath))
                SystemOpen.Open(OutputPath);
            else
                Layout.Current.ShowContinuePopup((OutputPath.Length == 0) ? "Select a song output folder first." : "The song output folder doesn't exist yet.");
        }

        bool IsConverting => (conversion != null) && conversion.IsRunning;

        // What has to be done before converting, or null
        string WhatsMissing()
        {
            if (OutputPath.Length == 0)
                return "Select a song output folder first";

            bool haveRocksmith = convertOptions.ConvertPsarc && (convertOptions.PsarcFiles.Count + convertOptions.PsarcFolders.Count > 0);
            bool haveRockBand = convertOptions.ConvertRockBand && (convertOptions.RockBandFolders.Count > 0);

            return (haveRocksmith || haveRockBand) ? null : "Nothing to convert: add songs below, and switch on converting them";
        }

        void ConvertClicked()
        {
            if (IsConverting)
            {
                conversion.Stop();

                return;
            }

            string missing = WhatsMissing();

            if (missing != null)
            {
                Layout.Current.ShowContinuePopup(missing + ".");

                return;
            }

            SaveOptions();

            StartConversion(new SongConversion(convertOptions));
        }

        void ConvertOneFolder()
        {
            if (IsConverting)
            {
                Layout.Current.ShowContinuePopup("Wait for the conversion to finish, or stop it first.");

                return;
            }

            if (OutputPath.Length == 0)
            {
                Layout.Current.ShowContinuePopup("Select a song output folder first.");

                return;
            }

            string folder = Layout.Current.GetFolder(null);

            if (string.IsNullOrEmpty(folder))
                return;

            SaveOptions();

            StartConversion(new SongConversion(convertOptions, folder));
        }

        void StartConversion(SongConversion newConversion)
        {
            conversion = newConversion;

            conversion.Start();
        }

        /// <summary>Shows how the conversion is going. Called every frame.</summary>
        public void Update()
        {
            // Read first: what it did is complete once it isn't running
            bool isConverting = IsConverting;

            string missing = isConverting ? null : WhatsMissing();

            convertButton.State = isConverting ? EActionState.Running : ((missing == null) ? EActionState.Ready : EActionState.Unavailable);

            UpdateStatus(isConverting, missing);

            bool haveProblems = (conversion != null) && (conversion.ProblemCount > 0);

            bool haveDetail = detailText.Text.Length > 0;

            if ((problemsButton.Visible != haveProblems) || (detailText.Visible != haveDetail))
            {
                problemsButton.Visible = haveProblems;
                detailText.Visible = haveDetail;

                UpdateContentLayout();
            }

            if (closeWhenStopped && !isConverting)
                CloseWanted = true;
        }

        void UpdateStatus(bool isConverting, string missing)
        {
            UITheme theme = Layout.Current.Theme;

            if (conversion == null)
            {
                statusText.Text = missing ?? "Ready to convert";
                detailText.Text = "";

                return;
            }

            string counts = Count(conversion.SongCount, "song");

            int numProblems = conversion.ProblemCount;

            if (numProblems > 0)
                counts += ", " + Count(numProblems, "problem");

            string state = isConverting ? (conversion.StopRequested ? "Stopping after this song" : "Converting") :
                (conversion.StopRequested ? "Stopped" : "Finished");

            statusText.Text = state + ": " + counts;
            statusText.TextColor = (numProblems > 0) ? theme.Warning : theme.Text;

            detailText.Text = isConverting ? conversion.CurrentSong : (missing ?? "");
        }

        static string Count(int count, string what)
        {
            return count + " " + what + ((count == 1) ? "" : "s");
        }

        void ShowProblems()
        {
            UITheme theme = Layout.Current.Theme;

            VerticalStack stack = new VerticalStack() { ChildSpacing = 10 };

            foreach (var problem in conversion.GetProblems(MaxProblemsShown))
            {
                VerticalStack problemStack = new VerticalStack() { ChildSpacing = 2 };
                stack.Children.Add(problemStack);

                problemStack.Children.Add(new FittedTextBlock()
                {
                    Text = problem.What,
                    TextFont = theme.SmallFont,
                    CutPosition = ETextCutPosition.Start,
                    DesiredWidth = ProblemWidth
                });

                problemStack.Children.Add(new FittedTextBlock()
                {
                    // An exception's message can have several lines
                    Text = problem.Reason.ReplaceLineEndings(" "),
                    TextFont = theme.SmallFont,
                    TextColor = theme.MutedText,
                    DesiredWidth = ProblemWidth
                });
            }

            int numMore = conversion.ProblemCount - stack.Children.Count;

            if (numMore > 0)
                stack.Children.Add(new TextBlock("and " + numMore + " more") { TextFont = theme.SmallFont, TextColor = theme.MutedText });

            Layout.Current.ShowPopup(new InputDialog(stack, new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true }),
                closeOnOutsideClick: false, dimBehind: true);
        }

        /// <summary>
        /// Whether the window can close now. While converting it asks first; <see cref="CloseWanted"/> then says when.
        /// </summary>
        public bool CanClose()
        {
            if (!IsConverting)
                return true;

            // Asked already
            if (askingToClose || closeWhenStopped)
                return false;

            askingToClose = true;

            Layout.Current.ShowPopup(new InputDialog(new TextBlock("Songs are still being converted."),
                new DialogInput
                {
                    Text = "Stop and Close",
                    Action = delegate
                    {
                        askingToClose = false;
                        closeWhenStopped = true;

                        conversion.Stop();
                    },
                    CloseOnInput = true,
                    IsPrimary = true
                },
                new DialogInput { Text = "Keep Converting", Action = delegate { askingToClose = false; }, CloseOnInput = true, IsCancel = true }),
                closeOnOutsideClick: false, dimBehind: true);

            return false;
        }
    }
}
