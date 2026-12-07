namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Which part of the journeys a process runs (<see cref="TestShard"/>). That the parts together hold every journey exactly
/// once is checked against the built tests before each CI run (tests/Invoke-DotNetTests.ps1).
/// </summary>
public sealed class TestShardTests
{
    [Theory]
    [InlineData("1/1", 1, 1)]
    [InlineData("2/3", 2, 3)]
    [InlineData("3/3", 3, 3)]
    public void A_part_is_named_by_its_number_and_how_many_there_are(string value, int number, int count)
    {
        var shard = TestShard.Parse(value);

        shard.Number.ShouldBe(number);
        shard.Count.ShouldBe(count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("3")]
    [InlineData("0/3")]
    [InlineData("4/3")]
    [InlineData("1/0")]
    [InlineData("-1/3")]
    [InlineData("1/3/5")]
    [InlineData("one/three")]
    public void A_part_that_does_not_exist_stops_the_run_rather_than_running_none_or_all(string value) =>
        Should.Throw<ArgumentException>(() => TestShard.Parse(value)).Message.ShouldContain(TestShard.Variable);

    [Fact]
    public void Each_class_falls_in_one_part_always_the_same_and_the_parts_are_of_like_size()
    {
        var classes = typeof(TestShardTests).Assembly.GetTypes().Select(type => type.FullName!).ToList();
        var parts = classes.Select(name => TestShard.PartOf(name, 3)).ToList();

        parts.ShouldAllBe(part => part >= 1 && part <= 3);
        classes.Select(name => TestShard.PartOf(name, 3)).ShouldBe(parts, "the part comes from the name alone, the same in every process");
        foreach (var part in Enumerable.Range(1, 3))
        {
            parts.Count(p => p == part).ShouldBeInRange(classes.Count / 5, classes.Count / 2, $"part {part} of 3 has about a third of the classes");
        }
    }
}
