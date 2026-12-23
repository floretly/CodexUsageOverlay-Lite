using System.Drawing;
using System.Windows.Forms;

namespace QuotaBar
{
    internal enum OverlayMouseAction
    {
        None,
        ExitApplication
    }

    internal static class OverlayInteraction
    {
        internal static int GetCenteredOverlayLeft(int windowLeft, int windowWidth, int overlayWidth)
        {
            return windowLeft + (windowWidth - overlayWidth) / 2;
        }

        internal static int GetCenteredContentLeft(
            int canvasWidth,
            int contentWidth,
            int horizontalOffset = 0)
        {
            return (canvasWidth - contentWidth) / 2 + horizontalOffset;
        }

        internal static int GetHeaderLeft(int canvasWidth, int contentWidth, int horizontalOffset)
        {
            // Keep the right-hand controls and the update badge inside compact windows.
            return System.Math.Min(GetCenteredContentLeft(canvasWidth, contentWidth, horizontalOffset),
                canvasWidth - contentWidth - 4);
        }

        internal static Rectangle ScaleHeaderHitArea(Rectangle area, int left, float scale)
        {
            // Keep the vertical target generous when compacting the label row.
            return Rectangle.FromLTRB(
                left + (int)System.Math.Round((area.Left - left) * scale), area.Top,
                left + (int)System.Math.Round((area.Right - left) * scale), area.Bottom);
        }

        internal static Rectangle GetMainUsageBounds(
            int resetRadarLeft,
            int headerHeight,
            int leftMargin = 10,
            int rightGap = 4)
        {
            return new Rectangle(
                leftMargin,
                0,
                System.Math.Max(40, resetRadarLeft - leftMargin - rightGap),
                System.Math.Max(1, headerHeight - 2));
        }

        internal static OverlayMouseAction DecideMouseUp(
            MouseButtons button,
            Point logicalLocation,
            Rectangle mainUsageBounds,
            bool rightDownStartedInMainUsage)
        {
            return button == MouseButtons.Right && rightDownStartedInMainUsage &&
                mainUsageBounds.Contains(logicalLocation)
                ? OverlayMouseAction.ExitApplication
                : OverlayMouseAction.None;
        }
    }
}
