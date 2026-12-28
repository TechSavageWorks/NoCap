namespace NoCap
{
    /// <summary>Output area: extra file formats, the editor's Send to destinations and after-capture outputs.</summary>
    internal sealed partial class NoCapApp
    {
        partial void InitOutputs() => Output.Outputs.Init(this);
    }
}
