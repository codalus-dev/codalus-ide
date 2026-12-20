using Codalus.Plugins.Protocol;
using Codalus.Shell.ViewModels;
using Codalus.Workbench.Hosting;
using Xunit;

namespace Codalus.Shell.Tests;

/// <summary>
/// Show in Pull Requests selects the pull request even when another reload of the list overtakes its own: the window's
/// first opening reloads the list, which cancelled the reload <see cref="PullRequestsViewModel.SelectAsync"/> waited on,
/// so nothing was selected (HostingShellTests on Windows, PR #808's run 50245418367).
/// </summary>
public sealed class PullRequestsSelectTests
{
    [Fact]
    public async Task A_pull_request_asked_for_is_selected_when_another_reload_overtakes_the_one_it_waited_on()
    {
        var actions = new StandInHosting();
        using var list = new PullRequestsViewModel(actions);

        var select = list.SelectAsync("7"); // not listed yet: it reloads
        var overtaking = list.ReloadAsync(); // the window opening: it cancels the first
        actions.Answer(0);
        actions.Answer(1);
        await select;
        await overtaking;

        Assert.Equal("7", list.Selected?.PullRequest.Number);

        // Asked for once: a later reload keeps the selection the user makes, not the one asked for before.
        list.Selected = list.Rows.Single(r => r.PullRequest.Number == "8");
        var again = list.ReloadAsync();
        actions.Answer(2);
        await again;
        Assert.Equal("8", list.Selected?.PullRequest.Number);
    }

    [Fact]
    public async Task Select_returns_once_the_reload_that_overtook_its_own_has_selected_the_pull_request()
    {
        // Create Pull Request awaits SelectAsync and goes on as if the new pull request were selected; under load the
        // refresh after the push overtook the select's reload, and it returned with nothing selected yet
        // (HostingShellTests, a full local run of M78a).
        var actions = new StandInHosting();
        using var list = new PullRequestsViewModel(actions);

        var select = list.SelectAsync("7");
        var overtaking = list.ReloadAsync();
        actions.Answer(0); // the select's own reload lands, cancelled
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(select.IsCompleted, "SelectAsync returned before the list holding the pull request was read");

        actions.Answer(1);
        await select;
        Assert.Equal("7", list.Selected?.PullRequest.Number);
        await overtaking;
    }

    private sealed class StandInHosting : IHostingActions
    {
        private readonly List<TaskCompletionSource<IReadOnlyList<PullRequestDto>>> _requests = [];

        public HostingMatch? Match { get; } = new(
            new HostingProviderInfo("github", "GitHub", "codalus.github", ["github.com"], null),
            new HostingRepositoryDto("contoso/app", "contoso", "app", "https://github.com/contoso/app", "github.com", "origin"));

        public HostingProviderInfo? Suggested => null;

        public bool HasRepository => true;

        public string? CurrentBranch => "main";

        /// <summary>Answers the request made <paramref name="index"/>th with pull requests #7 and #8, whether or not it was cancelled.</summary>
        public void Answer(int index) => _requests[index].SetResult([Pull("7"), Pull("8")]);

        public Task<IReadOnlyList<PullRequestDto>> PullRequestsAsync(string filter, CancellationToken cancellationToken)
        {
            var request = new TaskCompletionSource<IReadOnlyList<PullRequestDto>>(TaskCreationOptions.RunContinuationsAsynchronously);
            _requests.Add(request);
            return request.Task;
        }

        private static PullRequestDto Pull(string number) =>
            new(number, "Change " + number, "ada", "feature/" + number, "main", "https://github.com/contoso/app/pull/" + number, "#" + number, false, "open", null, null, null, null, null, []);

        public Task<PullRequestDetailsDto> PullRequestAsync(string number, CancellationToken cancellationToken) =>
            new TaskCompletionSource<PullRequestDetailsDto>().Task; // details aren't this test's

        public Task<IReadOnlyList<WorkItemDto>> WorkItemsAsync(bool assignedToMe, string? text, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<WorkItemDto>>([]);

        public Task CheckOutAsync(PullRequestDto pullRequest) => Task.CompletedTask;

        public void CreatePullRequest()
        {
        }

        public void SignIn(string? providerId)
        {
        }

        public void OpenUrl(string url)
        {
        }

        public Task OpenFileAsync(string relativePath, int line) => Task.CompletedTask;

        public void Mention(string reference)
        {
        }
    }
}
