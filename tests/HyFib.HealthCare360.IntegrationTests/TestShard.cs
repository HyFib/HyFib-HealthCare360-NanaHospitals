using System.Buffers.Binary;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using Xunit.Sdk;
using Xunit.v3;

namespace HyFib.HealthCare360.IntegrationTests;

/// <summary>
/// Runs one part of the journeys when <see cref="Variable"/> names it, such as <c>2/3</c> for the second of three, so that CI
/// can run them as several processes at once. Within a process they share one server and run one at a time
/// (AssemblyInfo.cs); each process has a server and database of its own, which <see cref="TestDatabase.ServerVariable"/>
/// places on a PostgreSQL of its own. A test class falls in the part a hash of its name gives, and a collection with a
/// definition, such as <see cref="MidnightInIndiaCollection"/> with its server on a clock, falls in it whole, by its name:
/// every test runs in exactly one part, a fixture is never made twice, and a new test needs no list kept. Unset, every test
/// runs.
/// </summary>
public sealed class TestShard
{
    public const string Variable = "HC360_TEST_SHARD";

    private TestShard(int number, int count)
    {
        Number = number;
        Count = count;
    }

    /// <summary>Which part, from 1 to <see cref="Count"/>.</summary>
    public int Number { get; }

    public int Count { get; }

    /// <summary>The part <see cref="Variable"/> names; null when it is unset, for every test.</summary>
    public static TestShard? FromEnvironment() =>
        Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } value ? Parse(value) : null;

    public static TestShard Parse(string value)
    {
        var parts = value.Split('/');
        if (parts.Length == 2 && int.TryParse(parts[0], out var number) && int.TryParse(parts[1], out var count) && count >= 1 && number >= 1 && number <= count)
        {
            return new TestShard(number, count);
        }

        throw new ArgumentException($"{Variable} is \"{value}\": it names one part of the journeys as its number and how many there are, such as 2/3 for the second of three.", nameof(value));
    }

    /// <summary>Whether <paramref name="testCase"/> runs in this part.</summary>
    public bool Includes(ITestCase testCase) => PartOf(KeyOf(testCase), Count) == Number;

    /// <summary>The part, from 1 to <paramref name="count"/>, of the class or collection <paramref name="key"/> names.</summary>
    internal static int PartOf(string key, int count) =>
        (int)(BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(key))) % (uint)count) + 1;

    /// <summary>
    /// The collection's name for a test in a collection with a definition, which may hold a fixture its classes share; the
    /// class's full name otherwise.
    /// </summary>
    internal static string KeyOf(ITestCase testCase) =>
        testCase is IXunitTestCase { TestCollection.CollectionDefinition: not null } test
            ? "collection " + test.TestCollection.TestCollectionDisplayName
            : testCase.TestClassName ?? testCase.TestCaseDisplayName;
}

/// <summary>xUnit's own test framework, which finds only the tests of the part <see cref="TestShard.Variable"/> names.</summary>
public sealed class ShardedTestFramework : XunitTestFramework
{
    public ShardedTestFramework()
    {
    }

    public ShardedTestFramework(string? configFileName)
        : base(configFileName)
    {
    }

    protected override ITestFrameworkDiscoverer CreateDiscoverer(Assembly assembly)
    {
        var discoverer = base.CreateDiscoverer(assembly);
        return TestShard.FromEnvironment() is { } shard ? new ShardDiscoverer(discoverer, shard) : discoverer;
    }

    /// <summary>Hands on the tests xUnit finds in the part, and passes over the others.</summary>
    private sealed class ShardDiscoverer(ITestFrameworkDiscoverer discoverer, TestShard shard) : ITestFrameworkDiscoverer, IAsyncDisposable
    {
        public ITestAssembly TestAssembly => discoverer.TestAssembly;

        public ValueTask Find(
            Func<ITestCase, ValueTask<bool>> callback,
            ITestFrameworkDiscoveryOptions discoveryOptions,
            Type[]? types = null,
            CancellationToken? cancellationToken = null) =>
            discoverer.Find(testCase => shard.Includes(testCase) ? callback(testCase) : new ValueTask<bool>(true), discoveryOptions, types, cancellationToken);

        public ValueTask DisposeAsync() => discoverer is IAsyncDisposable disposable ? disposable.DisposeAsync() : default;
    }
}
