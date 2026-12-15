namespace GatherChill.Enums
{
    /// <summary>How assist mode picks its gathering buffs.</summary>
    public enum AssistBuffMode
    {
        Auto = 0,   // the planner + buff rules decide
        Custom = 1, // cast exactly what the Custom profile has checked
    }
}
