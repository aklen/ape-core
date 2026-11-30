namespace Ape.Core.Scene.Runtime;

/// <summary>
/// Scene writes collected in <c>OnHostFrame</c>. Cache stays pending until the host applies the frame.
/// </summary>
internal interface IDeferredSceneProjection
{
    void CommitPublished();

    void AbandonPublished();
}
