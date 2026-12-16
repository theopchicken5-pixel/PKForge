namespace PKForge.App.Services;

/// <summary>
/// The iPhone build has no music player yet: the places that tell the Android player to step
/// aside or carry on talk to this silent one instead.
/// </summary>
internal sealed class SilentMusic
{
    public void MaybeAutostart() { }
    public void PauseForBackground() { }
    public void ResumeFromBackground() { }
    public void StepBack(bool on) { }
}
