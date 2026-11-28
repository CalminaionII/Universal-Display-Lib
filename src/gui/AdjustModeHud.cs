using System;
using Vintagestory.API.Client;

namespace UniversalDisplayLib
{
    /// <summary>
    /// The adjust mode as a small label just under the crosshair - shown only while the adjust key (the Turn key) is
    /// held and the aim is on something the wheel would adjust (a display, an item on one, or a placing ghost). It
    /// changes the moment the mode is cycled and goes when the key is let go.
    /// </summary>
    public sealed class AdjustModeHud : HudElement
    {
        readonly Func<bool> shouldShow;
        string shown;

        public AdjustModeHud(ICoreClientAPI capi, Func<bool> shouldShow) : base(capi)
        {
            this.shouldShow = shouldShow;
            ElementBounds dialog = ElementBounds.Fixed(EnumDialogArea.CenterMiddle, 0, 44, 320, 26);
            ElementBounds text = ElementBounds.Fixed(0, 0, 320, 26);
            CairoFont font = CairoFont.WhiteSmallText().WithOrientation(EnumTextOrientation.Center)
                .WithStroke(new double[] { 0, 0, 0, 1 }, 2);
            SingleComposer = capi.Gui.CreateCompo("universaldisplaylib-adjustmode", dialog)
                .AddDynamicText("", font, text, "mode")
                .Compose();
        }

        public override bool Focusable => false;
        public override bool ShouldReceiveKeyboardEvents() => false;

        /// <summary>Client tick: open / close and keep the text on the current mode.</summary>
        public void Update()
        {
            bool show;
            try { show = shouldShow(); }
            catch { show = false; }
            if (!show)
            {
                if (IsOpened()) TryClose();
                return;
            }
            string text = UniversalDisplayLibMod.ModeName(UniversalDisplayLibMod.HeldAdjust(capi) ?? UniversalDisplayLibMod.Mode);
            if (text != shown)
            {
                SingleComposer.GetDynamicText("mode").SetNewText(text);
                shown = text;
            }
            if (!IsOpened()) TryOpen();
        }
    }
}
