namespace MiniMes.Tests;

// xUnit runs test classes in parallel, but classes in the same collection run one after another.
// All database tests share one database, so every such class needs this attribute:
// [Collection(DatabaseCollection.Name)]
[CollectionDefinition(Name)]
public class DatabaseCollection : ICollectionFixture<MesTestDatabase>
{
    public const string Name = "Database";
}
