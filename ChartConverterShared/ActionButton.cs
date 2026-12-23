using UILayout;

namespace ChartConverter
{
    public enum EActionState
    {
        /// <summary>Clicking it starts the action.</summary>
        Ready,
        /// <summary>It can't start now: something is missing.</summary>
        Unavailable,
        /// <summary>Clicking it stops the action.</summary>
        Running
    }

    /// <summary>
    /// The window's main button, which starts something long and then stops it, in a color that shows which of the two it
    /// does. It still clicks when unavailable, for the owner to say what's missing.
    /// </summary>
    public class ActionButton : TextButton
    {
        // A muted red, not to look like an alarm, and dark enough for the white text on it
        static readonly UIColor RunningColor = new UIColor(165, 85, 85);

        static readonly UIColor ReadyTextColor = new UIColor(16, 18, 22);

        const float PressedBrightness = 0.75f;

        readonly string startText;
        readonly string stopText;

        EActionState state;

        public ActionButton(string startText, string stopText)
            : base(startText)
        {
            this.startText = startText;
            this.stopText = stopText;

            TextColor = ReadyTextColor;
        }

        /// <summary>The text changes with it: set a DesiredWidth that both fit, so nothing moves.</summary>
        public EActionState State
        {
            get { return state; }

            set
            {
                if (state == value)
                    return;

                state = value;

                Text = (state == EActionState.Running) ? stopText : startText;

                TextColor = state switch
                {
                    EActionState.Ready => ReadyTextColor,
                    EActionState.Running => UIColor.White,
                    _ => Layout.Current.Theme.MutedText * 0.7f
                };

                UpdateColors();
            }
        }

        // Also called by the base class's constructor
        protected override void UpdateColors()
        {
            UITheme theme = Layout.Current.Theme;

            if (state == EActionState.Unavailable)
            {
                Frame.FillColor = theme.Surface;
                Frame.BorderColor = theme.Border;

                return;
            }

            UIColor color = (state == EActionState.Running) ? RunningColor : theme.AccentFill;

            Frame.FillColor = IsPressed ? UIColor.Lerp(UIColor.Black, color, PressedBrightness) : color;
            Frame.BorderColor = IsMouseOver ? UIColor.White : color;
        }
    }
}
