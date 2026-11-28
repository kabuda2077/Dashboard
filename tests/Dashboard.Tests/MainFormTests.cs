using System.Runtime.InteropServices;

namespace Dashboard.Tests;

public sealed class MainFormTests
{
    [Fact]
    public void WebViewAbortIsRecognizedAsRecoverableInitializationFailure()
    {
#pragma warning disable CA2201 // Explicitly tests COMException HRESULT handling for WebView2 abort
        var aborted = new COMException("aborted", unchecked((int)0x80004004));

        Assert.True(MainForm.IsWebViewInitializationAborted(aborted));
        Assert.True(MainForm.IsWebViewInitializationAborted(new InvalidOperationException("wrapped", aborted)));
        Assert.False(MainForm.IsWebViewInitializationAborted(new COMException("failed", unchecked((int)0x80004005))));
#pragma warning restore CA2201
    }
}
