using HyFib.HealthCare360.Server;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Where the commands on the Server Node ask for a secret (the recovery key, the CA file's password): where the person who
/// runs them sees it. A script that checked a backup after an update kept the output of <c>backup verify</c>, and the
/// question with it: the command waited for an answer that nobody knew it wanted.
/// </summary>
public sealed class SecretPromptTests
{
    [Fact]
    public void A_question_is_asked_where_the_person_who_runs_the_command_sees_it()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        ServerCli.PromptWriter(output, outputKept: false, error, errorKept: false).ShouldBeSameAs(output);
        ServerCli.PromptWriter(output, outputKept: false, error, errorKept: true).ShouldBeSameAs(output);
        ServerCli.PromptWriter(output, outputKept: true, error, errorKept: false).ShouldBeSameAs(error, "the question would be kept with the output");
    }

    [Fact]
    public void Nothing_is_asked_where_nobody_would_see_it()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();

        ServerCli.PromptWriter(output, outputKept: true, error, errorKept: true).ShouldBeNull("the command stops and says how to give the secret");
    }
}
