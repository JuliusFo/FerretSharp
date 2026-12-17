using AngleSharp.Dom;
using Bunit;
using FerretSharp.UI.State;
using Microsoft.AspNetCore.Components;

namespace FerretSharp.UI.Tests.Components;

/// <summary>
/// The base of a component test with bUnit (WP-96, ADR 0055): the component renders without a browser, events are
/// dispatched like Blazor does (they bubble), and services it injects come from <see cref="App"/>, wired like the app.
/// Nothing of <c>wwwroot/js</c> runs: JS calls are answered loosely (default values, focus is recorded) – except the
/// dom.js calls whose answer a component needs to go on (<see cref="Dom"/>).
/// </summary>
public abstract class ComponentTest : BunitContext
{
    protected ComponentTest()
    {
        JSInterop.Mode = JSRuntimeMode.Loose;
        Services.AddFallbackServiceProvider(App.Services);

        Dom = JSInterop.SetupModule(DomModule.Path);
        // A window of 1200 × 800 with the button of a MenuButton from y 40 to 70, its left edge at x 100: [width, height, left, bottom, top].
        Dom.Setup<double[]>("placeBelow", _ => true).SetResult([1200, 800, 100, 70, 40]);
        Dom.Setup<double[]>("viewportSize").SetResult([1200, 800]);
    }

    /// <summary>The app's state classes and services (one table KUNDEN, in-memory stores).</summary>
    private protected TestApp App { get; } = new();

    /// <summary>dom.js, for a test that answers another call or checks one.</summary>
    protected BunitJSModuleInterop Dom { get; }

    /// <summary>
    /// The id of an element's <c>@ref</c>, read on the first render: once the element renders again, bUnit (2.15.2) leaves the
    /// attribute empty in its markup, and <c>ShouldBeElementReferenceTo</c> fails although the right element was meant.
    /// </summary>
    protected static string ReferenceOf(IElement element) =>
        element.GetAttribute("blazor:elementReference") is { Length: > 0 } id ? id : throw new InvalidOperationException("Read the reference on the first render.");

    /// <summary>Exactly one <c>FocusAsync</c> so far, on the element with this reference (<see cref="ReferenceOf"/>).</summary>
    protected void AssertFocused(string reference) =>
        Assert.Equal(reference, Assert.IsType<ElementReference>(JSInterop.VerifyFocusAsyncInvoke().Arguments[0]).Id);

    /// <summary>
    /// Finds the element and fires the event at it in one step on the renderer's dispatcher. bUnit refreshes a found element
    /// on each render, but reads its handler id on the test's thread and dispatches afterwards: a component that renders again
    /// from background work after it showed (a read that ends later) can replace the handler in between
    /// (<c>UnknownEventHandlerIdException</c> under load, <c>TableDesignerTests</c> 2026-12-16; a pause after <c>Find</c> does
    /// not reproduce it). A plain <c>Find</c> is enough for a component that renders only from the test's own events.
    /// </summary>
    protected static Task FireAsync<TComponent>(IRenderedComponent<TComponent> component, string selector, Func<IElement, Task> fire)
        where TComponent : IComponent =>
        component.InvokeAsync(() => fire(component.Find(selector)));

    protected static CancellationToken Ct => Xunit.TestContext.Current.CancellationToken;

    protected override async ValueTask DisposeAsyncCore()
    {
        try
        {
            await base.DisposeAsyncCore();
        }
        finally
        {
            await App.DisposeAsync(); // also when a component throws on being disposed: the test folder goes (review WP-96, 4)
        }
    }
}
