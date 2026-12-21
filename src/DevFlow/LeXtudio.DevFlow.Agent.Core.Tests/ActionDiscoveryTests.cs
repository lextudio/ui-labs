using Microsoft.Maui.DevFlow.Agent.Core;
using Xunit;

namespace LeXtudio.DevFlow.Agent.Core.Tests;

public sealed class ActionDiscoveryTests
{
    [DevFlowAction("discovery-tests.echo", Description = "Returns its argument.")]
    public static string Echo(string value) => value;

    [Fact]
    public void AnAssemblyThatCannotDeclareAnActionIsNotRead()
    {
        Assert.False(DevFlowAgentServiceBase.MayDeclareActions(typeof(object).Assembly));
        Assert.False(DevFlowAgentServiceBase.MayDeclareActions(typeof(System.Text.Json.JsonSerializer).Assembly));
    }

    [Fact]
    public void TheAttributeAssemblyAndOneThatReferencesItAreRead()
    {
        Assert.True(DevFlowAgentServiceBase.MayDeclareActions(typeof(DevFlowActionAttribute).Assembly));
        Assert.True(DevFlowAgentServiceBase.MayDeclareActions(typeof(ActionDiscoveryTests).Assembly));
    }

    [Fact]
    public void TheTypesThatLoadAreReadWhenOthersOfTheAssemblyDoNot()
    {
        var types = DevFlowAgentServiceBase.LoadableTypes(() => throw new System.Reflection.ReflectionTypeLoadException(
            new Type?[] { typeof(ActionDiscoveryTests), null }, new Exception?[] { null, new FileNotFoundException("System.Windows.Forms") }));

        Assert.Equal(new[] { typeof(ActionDiscoveryTests) }, types);
    }

    [Fact]
    public void AnActionOfAReferencingAssemblyIsFound()
    {
        var agent = new StubAgentService(new List<ElementInfo>());

        Assert.Contains("discovery-tests.echo", agent.DiscoverActionNames());
    }

    [Fact]
    public void OnlyAssembliesThatCanDeclareActionsHaveTheirTypesRead()
    {
        var agent = new StubAgentService(new List<ElementInfo>());

        agent.DiscoverActionNames();

        int loaded = AppDomain.CurrentDomain.GetAssemblies().Length;
        Assert.InRange(agent.ActionAssemblyTypeScans, 1, loaded - 1);
    }

    [Fact]
    public void AnAssemblyLoadedLaterDoesNotMakeTheOthersReadAgain()
    {
        var agent = new StubAgentService(new List<ElementInfo>());
        agent.DiscoverActionNames();
        int scans = agent.ActionAssemblyTypeScans;
        int loaded = AppDomain.CurrentDomain.GetAssemblies().Length;

        // A new assembly changes the count the agent watches; this one cannot declare an action.
        var context = new System.Runtime.Loader.AssemblyLoadContext("action-discovery-test", isCollectible: true);
        try
        {
            context.LoadFromAssemblyPath(typeof(System.Xml.Linq.XDocument).Assembly.Location);
            Assert.True(AppDomain.CurrentDomain.GetAssemblies().Length > loaded);

            Assert.Contains("discovery-tests.echo", agent.DiscoverActionNames());
            Assert.Equal(scans, agent.ActionAssemblyTypeScans);
        }
        finally
        {
            context.Unload();
        }
    }
}
