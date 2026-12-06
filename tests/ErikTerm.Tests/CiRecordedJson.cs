namespace ErikTerm.Tests;

/// <summary>
/// What gh and az print for the CI part, with made-up names, numbers and ids (the shapes follow gh's --json output and
/// the azure-devops extension's, which prints the SDK models' attributes in camelCase, enums as strings and dates with
/// "+00:00"). The unit tests never run either tool.
/// </summary>
internal static class CiRecordedJson
{
    /// <summary><c>gh pr view 44 --json …</c>: open, one failed check run, one running, one failed commit status, one passed.</summary>
    public const string GhPrOpen = """
        {"baseRefName":"main","headRefName":"fix/sonar-reliability","isDraft":false,
         "latestReviews":[{"author":{"login":"octo"},"authorAssociation":"MEMBER","body":"","submittedAt":"2026-12-06T09:01:12Z","state":"COMMENTED"}],
         "mergeCommit":null,"mergedAt":null,"number":44,"reviewDecision":"REVIEW_REQUIRED","state":"OPEN",
         "statusCheckRollup":[
          {"__typename":"CheckRun","completedAt":"2026-12-06T09:10:12Z","conclusion":"FAILURE","detailsUrl":"https://github.com/you/erikterm/actions/runs/12345/job/678","name":"test (windows)","startedAt":"2026-12-06T09:06:00Z","status":"COMPLETED","workflowName":"CI"},
          {"__typename":"CheckRun","completedAt":"0001-01-01T00:00:00Z","conclusion":"","detailsUrl":"https://github.com/you/erikterm/actions/runs/12345/job/679","name":"integration (macos)","startedAt":"2026-12-06T09:08:00Z","status":"IN_PROGRESS","workflowName":"CI"},
          {"__typename":"StatusContext","context":"SonarCloud Code Analysis","startedAt":"2026-12-06T09:05:00Z","state":"FAILURE","targetUrl":"https://sonarcloud.io/dashboard?id=you_erikterm"},
          {"__typename":"CheckRun","completedAt":"2026-12-06T09:09:51Z","conclusion":"SUCCESS","detailsUrl":"https://github.com/you/erikterm/actions/runs/12345/job/680","name":"test (linux)","startedAt":"2026-12-06T09:06:00Z","status":"COMPLETED","workflowName":"CI"}
         ],
         "title":"Resolve SonarCloud issues","url":"https://github.com/you/erikterm/pull/44"}
        """;

    /// <summary><c>gh pr view 44 --json …</c> after a squash merge.</summary>
    public const string GhPrMerged = """
        {"baseRefName":"main","headRefName":"fix/sonar-reliability","isDraft":false,"latestReviews":[{"state":"APPROVED"}],
         "mergeCommit":{"oid":"790bbba1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7"},"mergedAt":"2026-12-06T10:00:00Z","number":44,
         "reviewDecision":"APPROVED","state":"MERGED",
         "statusCheckRollup":[{"__typename":"CheckRun","completedAt":"2026-12-06T09:30:00Z","conclusion":"SUCCESS","detailsUrl":"https://github.com/you/erikterm/actions/runs/12400/job/700","name":"test (linux)","startedAt":"2026-12-06T09:26:00Z","status":"COMPLETED","workflowName":"CI"}],
         "title":"Resolve SonarCloud issues","url":"https://github.com/you/erikterm/pull/44"}
        """;

    /// <summary><c>gh run list --commit 790bbba… --json …</c>: the merge commit's CI run, still going.</summary>
    public const string GhRunsForMerge = """
        [{"conclusion":"","databaseId":990,"event":"push","headSha":"790bbba1c2d3e4f5a6b7c8d9e0f1a2b3c4d5e6f7","name":"CI","startedAt":"2026-12-06T10:00:20Z","status":"in_progress","updatedAt":"2026-12-06T10:02:00Z","url":"https://github.com/you/erikterm/actions/runs/990","workflowName":"CI"}]
        """;

    /// <summary><c>gh run list --branch main --event push --json …</c>: the newest commit's two runs, then an older one.</summary>
    public const string GhRunsLatestMain = """
        [{"conclusion":"success","databaseId":981,"event":"push","headSha":"aaaa1111bbbb2222","name":"CI","startedAt":"2026-12-06T08:00:00Z","status":"completed","updatedAt":"2026-12-06T08:06:00Z","url":"https://github.com/you/erikterm/actions/runs/981","workflowName":"CI"},
         {"conclusion":"failure","databaseId":982,"event":"push","headSha":"aaaa1111bbbb2222","name":"CodeQL","startedAt":"2026-12-06T08:00:00Z","status":"completed","updatedAt":"2026-12-06T08:04:00Z","url":"https://github.com/you/erikterm/actions/runs/982","workflowName":"CodeQL"},
         {"conclusion":"success","databaseId":970,"event":"push","headSha":"cccc3333dddd4444","name":"CI","startedAt":"2026-12-05T08:00:00Z","status":"completed","updatedAt":"2026-12-05T08:06:00Z","url":"https://github.com/you/erikterm/actions/runs/970","workflowName":"CI"}]
        """;

    /// <summary><c>gh run view 990 --json jobs</c>: done, running, waiting (never started: GitHub's zero time).</summary>
    public const string GhJobs = """
        {"jobs":[
          {"completedAt":"2026-12-06T10:04:04Z","conclusion":"success","databaseId":5001,"name":"test (linux)","startedAt":"2026-12-06T10:00:20Z","status":"completed","url":"https://github.com/you/erikterm/actions/runs/990/job/5001","steps":[]},
          {"completedAt":"0001-01-01T00:00:00Z","conclusion":"","databaseId":5002,"name":"test (windows)","startedAt":"2026-12-06T10:00:25Z","status":"in_progress","url":"https://github.com/you/erikterm/actions/runs/990/job/5002","steps":[]},
          {"completedAt":"0001-01-01T00:00:00Z","conclusion":"","databaseId":5003,"name":"release","startedAt":"0001-01-01T00:00:00Z","status":"waiting","url":"https://github.com/you/erikterm/actions/runs/990/job/5003","steps":[]}
        ]}
        """;

    /// <summary><c>az repos pr list --source-branch … --status active --top 1 …</c>.</summary>
    public const string AzPrList = """
        [{"pullRequestId":128,"codeReviewId":128,"title":"Add invoice export","status":"active","isDraft":false,
          "sourceRefName":"refs/heads/feature/invoice-export","targetRefName":"refs/heads/main",
          "creationDate":"2026-12-05T14:02:11.483920+00:00","closedDate":null,
          "lastMergeCommit":{"commitId":"9f1c2e7a4b3d5e6f708192a3b4c5d6e7f8091a2b","url":"https://dev.azure.com/contoso/_apis/git/repositories/1d2e/commits/9f1c"},
          "reviewers":[{"displayName":"Ann Lee","uniqueName":"ann@contoso.example","vote":10,"isRequired":true},
                       {"displayName":"[web]\\web Team","vote":0,"isRequired":null}],
          "repository":{"id":"1d2e3f40","name":"shop","remoteUrl":"https://contoso@dev.azure.com/contoso/web/_git/shop","project":{"id":"7a8b","name":"web"}},
          "url":"https://dev.azure.com/contoso/7a8b/_apis/git/repositories/1d2e/pullRequests/128",
          "workItemRefs":null}]
        """;

    /// <summary><c>az repos pr show --id 128 …</c> once completed: the merge commit and a linked work item.</summary>
    public const string AzPrCompleted = """
        {"pullRequestId":128,"title":"Add invoice export","status":"completed","isDraft":false,
         "sourceRefName":"refs/heads/feature/invoice-export","targetRefName":"refs/heads/main",
         "closedDate":"2026-12-06T09:58:00.120000+00:00",
         "lastMergeCommit":{"commitId":"77a9d21e0f1a2b3c4d5e6f708192a3b4c5d6e7f8"},
         "reviewers":[{"displayName":"Ann Lee","vote":10,"isRequired":true},{"displayName":"Bo Diaz","vote":5}],
         "workItemRefs":[{"id":"4312","url":"https://dev.azure.com/contoso/_apis/wit/workItems/4312"}]}
        """;

    /// <summary><c>az repos pr policy list --id 128 …</c>: build validation, reviewers, work items, comments.</summary>
    public const string AzPolicies = """
        [{"evaluationId":"5c0e","status":"running","startedDate":"2026-12-05T14:02:13.1+00:00","completedDate":null,
          "configuration":{"id":12,"isBlocking":true,"isEnabled":true,"type":{"displayName":"Build","id":"0609b952-1397-4640-95ec-e00a01b2c241"},
                           "settings":{"buildDefinitionId":7,"displayName":"","queueOnSourceUpdateOnly":true,"validDuration":720.0}},
          "context":{"buildId":20931,"buildDefinitionId":7,"buildDefinitionName":"shop-ci","isExpired":false}},
         {"evaluationId":"8d1f","status":"queued","configuration":{"id":13,"isBlocking":true,"type":{"displayName":"Minimum number of reviewers"},
          "settings":{"minimumApproverCount":2,"creatorVoteCounts":false}},"context":null},
         {"evaluationId":"9e2a","status":"approved","configuration":{"id":14,"isBlocking":true,"type":{"displayName":"Work item linking"},"settings":{}},"context":null},
         {"evaluationId":"af3b","status":"approved","configuration":{"id":15,"isBlocking":false,"type":{"displayName":"Comment requirements"},"settings":{}},"context":null},
         {"evaluationId":"b04c","status":"approved","configuration":{"id":16,"isBlocking":true,"isEnabled":false,"type":{"displayName":"Status"},"settings":{}},"context":null}]
        """;

    /// <summary><c>az pipelines runs list --branch refs/pull/128/merge …</c>: two runs of one pipeline (the newer counts), one of another.</summary>
    public const string AzPrRuns = """
        [{"id":20931,"buildNumber":"20261206.4","status":"inProgress","result":null,"reason":"pullRequest",
          "definition":{"id":7,"name":"PR validation"},"project":{"name":"web"},"sourceBranch":"refs/pull/128/merge",
          "sourceVersion":"9f1c2e7a4b3d5e6f708192a3b4c5d6e7f8091a2b","queueTime":"2026-12-06T09:10:01.220000+00:00","startTime":"2026-12-06T09:10:15.004000+00:00","finishTime":null,
          "triggerInfo":{"pr.number":"128"},"url":"https://dev.azure.com/contoso/7a8b/_apis/build/Builds/20931"},
         {"id":20920,"buildNumber":"20261206.1","status":"completed","result":"failed","reason":"pullRequest",
          "definition":{"id":7,"name":"PR validation"},"sourceBranch":"refs/pull/128/merge","sourceVersion":"1111aaaa2222bbbb",
          "startTime":"2026-12-06T08:00:00+00:00","finishTime":"2026-12-06T08:05:00+00:00"},
         {"id":20930,"buildNumber":"20261206.3","status":"completed","result":"succeeded","reason":"pullRequest",
          "definition":{"id":9,"name":"CI"},"sourceBranch":"refs/pull/128/merge","sourceVersion":"9f1c2e7a4b3d5e6f708192a3b4c5d6e7f8091a2b",
          "startTime":"2026-12-06T09:00:00+00:00","finishTime":"2026-12-06T09:11:47+00:00"}]
        """;

    /// <summary><c>az pipelines runs list --branch refs/heads/main …</c>: a batched run whose commit is after the merge, and an older one.</summary>
    public const string AzMainRuns = """
        [{"id":20940,"buildNumber":"20261206.5","status":"inProgress","result":null,"reason":"batchedCI",
          "definition":{"id":9,"name":"CI"},"sourceBranch":"refs/heads/main","sourceVersion":"88b0e32f1a2b3c4d5e6f708192a3b4c5d6e7f809",
          "startTime":"2026-12-06T10:05:00+00:00","finishTime":null},
         {"id":20935,"buildNumber":"20261206.4","status":"completed","result":"succeeded","reason":"batchedCI",
          "definition":{"id":9,"name":"CI"},"sourceBranch":"refs/heads/main","sourceVersion":"5555eeee6666ffff",
          "startTime":"2026-12-06T09:00:00+00:00","finishTime":"2026-12-06T09:20:00+00:00"}]
        """;

    /// <summary><c>az devops invoke --area build --resource timeline …</c>: stages, one waiting on an approval.</summary>
    public const string AzTimeline = """
        {"id":"t1","changeId":40,"records":[
          {"id":"s1","parentId":null,"type":"Stage","name":"Build","state":"completed","result":"succeeded","startTime":"2026-12-06T10:05:00+00:00","finishTime":"2026-12-06T10:10:12+00:00","order":1},
          {"id":"s3","parentId":null,"type":"Stage","name":"Deploy to staging","state":"pending","result":null,"startTime":null,"finishTime":null,"order":3},
          {"id":"s2","parentId":null,"type":"Stage","name":"Test","state":"completed","result":"succeededWithIssues","startTime":"2026-12-06T10:10:12+00:00","finishTime":"2026-12-06T10:18:52+00:00","order":2},
          {"id":"c1","parentId":"s3","type":"Checkpoint","name":"Checkpoint","state":"inProgress","result":null,"order":1},
          {"id":"a1","parentId":"c1","type":"Checkpoint.Approval","name":"Checkpoint.Approval","state":"inProgress","result":null,"order":1},
          {"id":"s4","parentId":null,"type":"Stage","name":"Deploy to production","state":"pending","result":null,"order":4},
          {"id":"j1","parentId":"s1","type":"Job","name":"Build job","state":"completed","result":"succeeded","order":1}
        ]}
        """;

    /// <summary>
    /// <c>gh run view 12345 --log-failed</c>: "job⇥step⇥time text" lines (a BOM on the first time, colours, a progress
    /// line redrawn with a carriage return), for two failed jobs.
    /// </summary>
    public const string GhLogFailed =
        "test (windows)\tRun tests\t\uFEFF2026-12-06T09:09:58.1234567Z \u001b[36;1mdotnet test\u001b[0m\n" +
        "test (windows)\tRun tests\t2026-12-06T09:10:01.0000000Z Restoring 10%\rRestoring 100%\n" +
        "test (windows)\tRun tests\t2026-12-06T09:10:02.0000000Z failed Export_keeps_the_currency\n" +
        "test (windows)\tRun tests\t2026-12-06T09:10:03.0000000Z ##[error]Process completed with exit code 1.\n" +
        "test (windows)\tRun tests\t2026-12-06T09:10:03.1000000Z \n" +
        "lint\tdotnet format\t2026-12-06T09:08:00.0000000Z src/Invoice.cs(4,1): error WHITESPACE\n";

    /// <summary>
    /// <c>az devops invoke --area build --resource timeline</c> for build 20931: a stage, its job, and two tasks, one
    /// failed with log 7.
    /// </summary>
    public const string AzFailedTimeline = """
        {"records":[
          {"id":"s1","parentId":null,"type":"Stage","name":"Build","state":"completed","result":"failed","order":1},
          {"id":"j1","parentId":"s1","type":"Job","name":"Build and test","state":"completed","result":"failed","order":1,"log":{"id":3}},
          {"id":"t1","parentId":"j1","type":"Task","name":"Restore","state":"completed","result":"succeeded","order":1,"log":{"id":5}},
          {"id":"t2","parentId":"j1","type":"Task","name":"Test","state":"completed","result":"failed","order":2,"log":{"id":7,"type":"Container","url":"https://dev.azure.com/contoso/web/_apis/build/builds/20931/logs/7"}}
        ]}
        """;

    /// <summary><c>az devops invoke --area build --resource logs … logId=7</c>: the log's lines as JSON.</summary>
    public const string AzLogLines = """
        {"count":3,"value":["2026-12-06T09:14:01.5123456Z ##[section]Starting: Test","2026-12-06T09:14:09.0000000Z Failed Invoice_export_keeps_the_currency","2026-12-06T09:14:10.0000000Z ##[error]Process completed with exit code 1."]}
        """;
}
