namespace V12.Basic.UI
{
    /// <summary>
    /// The small surface a controller (or any other input add-on) needs to drive
    /// a radial menu. Games can implement this with their own world-space wheel
    /// and still reuse <see cref="RadialMenuControllerComponent"/>.
    /// </summary>
    public interface IRadialMenu
    {
        bool IsOpen { get; }

        int ItemCount { get; }

        int SelectedIndex { get; set; }

        void Open();

        void Close();

        void Confirm();

        void Cancel();
    }
}
