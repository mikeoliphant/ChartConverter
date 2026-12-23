using System;
using UILayout;

namespace ChartConverter
{
    public class AboutDialog : InputDialog
    {
        const string ProjectUrl = "https://github.com/mikeoliphant/ChartConverter";

        public AboutDialog()
        {
            UITheme theme = Layout.Current.Theme;

            VerticalStack contents = new VerticalStack()
            {
                ChildSpacing = theme.SmallFont.TextHeight
            };

            // The version this was built as (<Version> in ChartConverter.csproj)
            Version version = typeof(AboutDialog).Assembly.GetName().Version;

            contents.Children.Add(new TextBlock("ChartConverter v" + version.ToString(3)));

            contents.Children.Add(SmallText("Copyright (c) Mike Oliphant"));
            contents.Children.Add(SmallText(ProjectUrl));

            SetContents(contents);

            AddInput(new DialogInput { Text = "Close", CloseOnInput = true, IsPrimary = true, IsCancel = true });
            AddInput(new DialogInput { Text = "View GitHub Project", Action = delegate { SystemOpen.Open(ProjectUrl); } });
        }

        static TextBlock SmallText(string text)
        {
            return new TextBlock(text)
            {
                TextColor = Layout.Current.Theme.MutedText,
                TextFont = Layout.Current.Theme.SmallFont
            };
        }
    }
}
