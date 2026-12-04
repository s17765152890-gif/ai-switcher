namespace AISwitcher;

internal readonly record struct DockShortcut(Keys Key, int Command, int? MacroIndex)
{
    public string Hint(bool shift) => "Ctrl + Alt + " + (shift ? "Shift + " : "")
        + (Key is >= Keys.D1 and <= Keys.D9 ? ((int)Key - (int)Keys.D0).ToString() : Key.ToString());

    public static IEnumerable<DockShortcut> ForSlots(int count)
    {
        for (int index = 0; index < count; index++)
            yield return new(Keys.D1 + index, index, index);

        DockAction[] actions = [DockAction.Return, DockAction.Previous, DockAction.Expand, DockAction.Reset];
        Keys[] overflow = [Keys.W, Keys.P, Keys.E, Keys.R];
        for (int index = 0; index < actions.Length; index++)
        {
            int position = count + index;
            yield return position < 9
                ? new(Keys.D1 + position, (int)actions[index], position)
                : new(overflow[index], (int)actions[index], null);
        }
        yield return new(Keys.H, (int)DockAction.ToggleAi, null);
    }
}
