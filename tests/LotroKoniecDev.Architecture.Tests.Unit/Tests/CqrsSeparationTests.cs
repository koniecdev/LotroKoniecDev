using System.Reflection;
using FluentValidation;
using LotroKoniecDev.Architecture.Tests.Unit.Shared;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using PatcherMessaging = LotroKoniecDev.Application.Abstractions.Messaging;
using TranslationSystemMessaging = LotroKoniecDev.SharedKernel.Messaging;

namespace LotroKoniecDev.Architecture.Tests.Unit.Tests;

/// <summary>
/// The CQRS read/write split (ADR-0002 amendment): queries read POCO read models through
/// <c>IApplicationReadDbContext</c>; commands mutate aggregates through repositories and
/// <c>IUnitOfWork</c>. Handlers use explicit constructor DI, so a constructor's parameters are the
/// handler's dependency list.
/// </summary>
/// <remarks>
/// A command handler may use the read context: <c>SaveTranslatedText</c> reads the committed row back
/// through the read model, so the response carries the submitter's and approver's display names
/// (ADR-0004). The split goes one way only: the write model never serves a query.
/// </remarks>
public sealed class CqrsSeparationTests
{
    private static readonly Type[] QueryHandlerInterfaces =
    [
        typeof(TranslationSystemMessaging.IQueryHandler<,>),
        typeof(PatcherMessaging.IQueryHandler<,>),
    ];

    private static readonly Type[] CommandHandlerInterfaces =
    [
        typeof(TranslationSystemMessaging.ICommandHandler<,>),
        typeof(PatcherMessaging.ICommandHandler<,>),
    ];

    [Fact]
    public void QueryHandlers_ConstructorDependencies_NeverReachTheWriteSide()
    {
        IReadOnlyList<Type> queryHandlers = ProductionTypes.ImplementingAny(QueryHandlerInterfaces);
        queryHandlers.ShouldNotBeEmpty("no query handler was discovered — the rule would pass vacuously");

        List<string> violations = queryHandlers
            .SelectMany(handler => DependenciesOf(handler)
                .Where(IsWriteSide)
                .Select(dependency => $"{handler.FullName} <- {dependency.Name}"))
            .ToList();

        violations.ShouldBeEmpty(
            $"A query reads the read models — repositories, the unit of work and the write DbContext are the command side:{ViolationReport.Format(violations)}");
    }

    [Theory]
    [InlineData(typeof(ITranslationRepository))]
    [InlineData(typeof(ICatalogEntryRepository))]
    [InlineData(typeof(ICompanionDatasetRepository))]
    public void IsWriteSide_Repository_CountsWithAndWithoutTheSharedBase(Type repository) =>
        IsWriteSide(repository).ShouldBeTrue();

    [Fact]
    public void CommandHandlers_ConstructorDependencies_AlwaysIncludeTheValidatorOfTheirCommand()
    {
        IReadOnlyList<Type> commandHandlers = ProductionTypes.ImplementingAny(CommandHandlerInterfaces);
        commandHandlers.ShouldNotBeEmpty("no command handler was discovered — the rule would pass vacuously");

        List<string> violations = commandHandlers
            .Where(handler => !InjectsItsOwnValidator(handler))
            .Select(handler => handler.FullName!)
            .ToList();

        violations.ShouldBeEmpty(
            $"FluentValidation is for commands: the handler injects IValidator<TCommand> and maps failures to a Result, never throws:{ViolationReport.Format(violations)}");
    }

    private static bool InjectsItsOwnValidator(Type handler)
    {
        IReadOnlyList<Type> dependencies = DependenciesOf(handler);

        return ProductionTypes.ClosedInterfacesOf(handler, CommandHandlerInterfaces)
            .Select(handlerInterface => typeof(IValidator<>).MakeGenericType(handlerInterface.GetGenericArguments()[0]))
            .All(dependencies.Contains);
    }

    private static IReadOnlyList<Type> DependenciesOf(Type handler) =>
        handler.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .SelectMany(constructor => constructor.GetParameters())
            .Select(parameter => parameter.ParameterType)
            .ToList();

    /// <summary>A repository that offers no load does not extend <c>IRepository</c> (ADR-0086).</summary>
    private static bool IsRepositoryOfTheTranslationSystem(Type dependency) =>
        dependency is { IsInterface: true, Namespace: { } @namespace }
        && @namespace.StartsWith(Namespaces.TranslationSystemDomain, StringComparison.Ordinal)
        && @namespace.EndsWith(".Repositories", StringComparison.Ordinal);

    private static bool IsWriteSide(Type dependency) =>
        dependency == typeof(IUnitOfWork)
        || ProductionTypes.Implements(dependency, typeof(IRepository<,>))
        || IsRepositoryOfTheTranslationSystem(dependency)
        || dependency.Namespace?.StartsWith(Namespaces.TranslationSystemWriteDbContexts, StringComparison.Ordinal) == true;
}
