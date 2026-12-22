using Hospital.Tests;
using Hospital.Tests.Unit;

// Usage:
//   dotnet run --project tests/Hospital.Tests            run everything
//   dotnet run --project tests/Hospital.Tests -- sync    only the tests whose area or name contains "sync"
//
// Exit code: 0 all passed, 1 at least one failed, 2 the filter matched nothing.

var registry = new TestRegistry();

StoreTests.Register(registry);
SyncTests.Register(registry);
ExchangeTests.Register(registry);
ClinicalTests.Register(registry);
AccessTests.Register(registry);
RedactionTests.Register(registry);
ScopeTests.Register(registry);
VocabularyTests.Register(registry);
PermissionTests.Register(registry);
BindingTests.Register(registry);
MaintenanceTests.Register(registry);
PrintTests.Register(registry);
BillingDocumentTests.Register(registry);
PrintingTests.Register(registry);
RoutingTests.Register(registry);
TriageTests.Register(registry);
ConsoleTests.Register(registry);
ScreenTests.Register(registry);
WiringTests.Register(registry);
EnvFileTests.Register(registry);
SetupTests.Register(registry);
CloudAddressTests.Register(registry);
AuditTests.Register(registry);
ConsultationFeeTests.Register(registry);
ListQueryTests.Register(registry);
FactsTests.Register(registry);
TillTests.Register(registry);
InstallerTests.Register(registry);

var filter = args.Length == 0 ? null : string.Join(" ", args);

return await TestRunner.RunAsync(registry, filter, Console.Out);
