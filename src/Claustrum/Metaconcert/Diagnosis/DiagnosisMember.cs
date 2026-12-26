namespace Claustrum.Metaconcert;

/// <summary>A member of one run and where its file came from: the start pause names both, and the person says go to these.</summary>
internal sealed record DiagnosisMember(MemberFile File, string Origin, bool FromRepository = false, bool Replaces = false)
{
    public string Name => File.Name;
}
