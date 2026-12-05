using System.Reflection;
using System.Reflection.Emit;
using HyFib.HealthCare360.Modules.Patients.Domain;
using HyFib.HealthCare360.Modules.Privacy.Domain;
using HyFib.HealthCare360.Modules.Privacy.Services;
using HyFib.HealthCare360.Platform.Contracts;
using HyFib.HealthCare360.Platform.Messaging;
using HyFib.HealthCare360.Platform.Modules;
using HyFib.HealthCare360.Platform.Persistence;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace HyFib.HealthCare360.ArchitectureTests;

/// <summary>
/// Every column of the database that names a patient is declared by a module's <see cref="IPatientMergeMap"/>: moved to the
/// record kept when two records are merged, by a handler that works on it, or kept on the duplicate for a stated reason
/// (review of 4 December 2026, "the merge handlers list entities by hand"). Before, each handler listed the records it moved,
/// and a new record naming a patient stayed on a merged-away UHID without anyone deciding so: an emergency case and its
/// medico-legal entry, a patient's death (platform-integrity-1), a dialysis booking (platform-integrity-2).
/// </summary>
public sealed class PatientMergeCoverageTests
{
    /// <summary>
    /// The columns found without a decision when this test was written, to be decided one by one (moved or kept, in their
    /// module's map). The list only shrinks: a column decided is taken off it, and a new column must be decided at once.
    /// </summary>
    private static readonly HashSet<string> NotYetDecided = new(StringComparer.Ordinal)
    {
    };

    private static readonly Lazy<IModel> Model = new(() =>
    {
        using var scope = EndpointAuthorizationTests.App.Value.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<HospitalDbContext>().Model;
    });

    private static readonly Lazy<IReadOnlyList<PatientMergeRule>> Rules = new(() =>
    {
        var map = new PatientMergeMap();
        foreach (var type in OurTypes().Where(t => t is { IsClass: true, IsAbstract: false } && typeof(IPatientMergeMap).IsAssignableFrom(t)))
        {
            ((IPatientMergeMap)Activator.CreateInstance(type, nonPublic: true)!).Describe(map);
        }

        return map.Rules;
    });

    [Fact]
    public void Every_patient_column_is_moved_or_kept_by_a_modules_decision()
    {
        var declared = Rules.Value.Select(Name).ToHashSet(StringComparer.Ordinal);
        PatientColumns().Where(c => !declared.Contains(c) && !NotYetDecided.Contains(c)).Order(StringComparer.Ordinal)
            .ShouldBeEmpty("Declare in the module's IPatientMergeMap whether a merge moves these to the record kept, and by which handler, or keeps them, and why");
    }

    [Fact]
    public void A_column_decided_is_off_the_list_of_those_not_yet_decided_and_each_is_decided_once()
    {
        var names = Rules.Value.Select(Name).ToList();
        names.Where(NotYetDecided.Contains).ShouldBeEmpty("Take these off NotYetDecided: they are decided");
        names.GroupBy(n => n, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ShouldBeEmpty("Decided twice");
        NotYetDecided.Except(PatientColumns(), StringComparer.Ordinal).ShouldBeEmpty("Not patient columns of the database any more");
        names.Except(PatientColumns(), StringComparer.Ordinal).ShouldBeEmpty("Declared, but not a patient column of the database");
    }

    [Fact]
    public void What_is_said_to_move_a_record_works_on_it()
    {
        var problems = Rules.Value.Where(r => r.MovedBy is { } by && !References(by, r.Entity))
            .Select(r => $"{Name(r)}: {r.MovedBy!.Name}")
            .ToList();
        problems.ShouldBeEmpty("The type said to move these never names the entity");
    }

    /// <summary>
    /// A patient's data summary (DPDP Act 2023 s11) counts the records of a table the merge keeps on the duplicate for the
    /// records merged into the patient too (<see cref="PersonalDataSource.KeptAsIssued"/>), so the record kept's summary still
    /// shows them. Before, only the Diagnostics tables were counted so, while the merge keeps others on the duplicate.
    /// </summary>
    [Fact]
    public void Every_counted_table_the_merge_keeps_on_the_duplicate_is_counted_across_the_merge_by_the_data_summary()
    {
        var kept = Rules.Value.Where(r => r.KeptBecause is not null).Select(r => (r.Entity, r.Property)).ToHashSet();
        PersonalDataCatalogue.Sources
            .Where(s => s.Counted && !s.KeptAsIssued
                && PersonalDataInventory.Resolve(Model.Value, s) is { } found && kept.Contains((found.Entity.ClrType, found.Patient.Name)))
            .Select(s => $"{s.Table}.{s.Column}")
            .Order(StringComparer.Ordinal)
            .ShouldBeEmpty("A merge keeps these on the duplicate: mark them KeptAsIssued in PersonalDataCatalogue, so the record kept's data summary counts them");
    }


    private static string Name(PatientMergeRule rule) => Name(rule.Entity, rule.Property);

    /// <summary>The entity's name and the column's; the entity's full name where two entities share a name.</summary>
    private static string Name(Type entity, string property) =>
        $"{(Model.Value.GetEntityTypes().Count(e => e.ClrType.Name == entity.Name) > 1 ? entity.FullName : entity.Name)}.{property}";

    /// <summary>The Guid columns named *PatientId of every entity but the patient's own record.</summary>
    private static List<string> PatientColumns() =>
        PatientColumnsByEntity().Select(c => Name(c.Entity, c.Property)).Distinct(StringComparer.Ordinal).ToList();

    private static IEnumerable<(Type Entity, string Property)> PatientColumnsByEntity() =>
        Model.Value.GetEntityTypes()
            .Where(e => e.ClrType != typeof(Patient) && !e.IsOwned() && !e.HasSharedClrType)
            .SelectMany(e => e.GetProperties()
                .Where(p => p.Name.EndsWith("PatientId", StringComparison.Ordinal) && (p.ClrType == typeof(Guid) || p.ClrType == typeof(Guid?)))
                .Select(p => (e.ClrType, p.Name)));

    private static IEnumerable<Type> OurTypes() =>
        EndpointAuthorizationTests.App.Value.Services.GetRequiredService<ModuleCatalog>().Assemblies
            .Concat(AppDomain.CurrentDomain.GetAssemblies())
            .Distinct()
            .Where(a => a.GetName().Name?.StartsWith("HyFib.HealthCare360.", StringComparison.Ordinal) == true && !a.IsDynamic)
            .SelectMany(a =>
            {
                try
                {
                    return a.GetTypes();
                }
                catch (ReflectionTypeLoadException e)
                {
                    return e.Types.OfType<Type>();
                }
            });

    /// <summary>Whether any method of <paramref name="type"/>, or of a type nested in it (lambdas, async state machines), names <paramref name="entity"/>.</summary>
    private static bool References(Type type, Type entity)
    {
        var types = new List<Type> { type };
        for (var i = 0; i < types.Count; i++)
        {
            types.AddRange(types[i].GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
        }

        const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        return types.SelectMany(t => t.GetMethods(all).Cast<MethodBase>().Concat(t.GetConstructors(all))).Any(m => Names(m, entity));
    }

    private static bool Names(MethodBase method, Type entity)
    {
        var il = method.GetMethodBody()?.GetILAsByteArray();
        if (il is null)
        {
            return false;
        }

        var typeArguments = method.DeclaringType is { IsGenericType: true } declaring ? declaring.GetGenericArguments() : null;
        var methodArguments = method.IsGenericMethod ? method.GetGenericArguments() : null;
        for (var at = 0; at < il.Length;)
        {
            var code = il[at] == 0xFE ? TwoByte[il[at + 1]] : OneByte[il[at]];
            at += code.Size;
            switch (code.OperandType)
            {
                case OperandType.InlineMethod or OperandType.InlineType or OperandType.InlineTok or OperandType.InlineField:
                    try
                    {
                        var member = method.Module.ResolveMember(BitConverter.ToInt32(il, at), typeArguments, methodArguments);
                        if (Mentions(member, entity))
                        {
                            return true;
                        }
                    }
                    catch (ArgumentException)
                    {
                        // A member this reading cannot resolve: framework code.
                    }

                    at += 4;
                    break;
                case OperandType.InlineSwitch:
                    at += 4 + (4 * BitConverter.ToInt32(il, at));
                    break;
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar:
                    at += 1;
                    break;
                case OperandType.InlineVar:
                    at += 2;
                    break;
                case OperandType.InlineI8 or OperandType.InlineR:
                    at += 8;
                    break;
                default:
                    at += 4;
                    break;
            }
        }

        return false;
    }

    private static bool Mentions(MemberInfo? member, Type entity) => member switch
    {
        Type t => Contains(t, entity),
        MethodInfo m => Contains(m.DeclaringType, entity) || (m.IsGenericMethod && m.GetGenericArguments().Any(a => Contains(a, entity))),
        MemberInfo other => Contains(other.DeclaringType, entity),
        _ => false,
    };

    private static bool Contains(Type? type, Type entity) =>
        type is not null && (type == entity || (type.IsGenericType && type.GetGenericArguments().Any(a => Contains(a, entity))) || (type.HasElementType && Contains(type.GetElementType(), entity)));

    private static readonly OpCode[] OneByte = new OpCode[0x100];
    private static readonly OpCode[] TwoByte = new OpCode[0x100];

    static PatientMergeCoverageTests()
    {
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            var code = (OpCode)field.GetValue(null)!;
            var value = unchecked((ushort)code.Value);
            if (code.Size == 1)
            {
                OneByte[value] = code;
            }
            else
            {
                TwoByte[value & 0xFF] = code;
            }
        }
    }
}
