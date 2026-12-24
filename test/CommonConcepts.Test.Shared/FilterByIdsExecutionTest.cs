/*
    Copyright (C) 2014 Omega software d.o.o.

    This file is part of Rhetos.

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as
    published by the Free Software Foundation, either version 3 of the
    License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/

using Autofac;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.TestCommon;
using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
#if !RHETOS_EF6
using Microsoft.EntityFrameworkCore;
#endif

namespace CommonConcepts.Test
{
    /// <summary>
    /// When the filters by IDs (see <see cref="FilterByIdsTest"/>) read the IDs.
    /// The filters that take only IDs or items read them when the filter is created, also if they are a database query.
    /// The generic filters In and NotIn add a database query to the SQL as a subquery.
    /// </summary>
    [TestClass]
    public class FilterByIdsExecutionTest
    {
        private const int LargeIdListSize = FilterByIdsTest.LargeIdListSize;

        [TestMethod]
        [DataRow("Filter", 0)]
        [DataRow("Filter", 1)]
        [DataRow("Filter", 3)]
        [DataRow("Filter", LargeIdListSize)]
        [DataRow("Query(ids)", 0)]
        [DataRow("Query(ids)", 1)]
        [DataRow("Query(ids)", 3)]
        [DataRow("Query(ids)", LargeIdListSize)]
        [DataRow("Query(items)", 0)]
        [DataRow("Query(items)", 1)]
        [DataRow("Query(items)", 3)]
        [DataRow("Query(items)", LargeIdListSize)]
        [DataRow("In on nullable property", 0)]
        [DataRow("In on nullable property", 1)]
        [DataRow("In on nullable property", 3)]
        [DataRow("In on nullable property", LargeIdListSize)]
        public void LaterChangesOfIdsAreNotSeen(string filter, int idCount)
        {
            using var scope = TestScope.Create();
            var storedIds = CreateIds(LargeIdListSize + 10);
            ReplaceRecords(scope, storedIds);
            var requestedIds = storedIds.Take(idCount).ToList();

            var forms = new (string Name, Func<List<Guid>, IEnumerable<Guid>> Create)[]
            {
                ("list", ids => ids),
                ("unread sequence", ids => ids.Where(_ => true)),
            };
            var changes = new (string Name, Action<List<Guid>> Change)[]
            {
                ("removed", ids => ids.RemoveRange(0, Math.Min(ids.Count, 2))),
                ("added", ids => ids.AddRange(storedIds.TakeLast(10))),
                ("cleared", ids => ids.Clear()),
            };

            string readAfterChange(Func<List<Guid>, IEnumerable<Guid>> createForm, Action<List<Guid>> change, bool isExecutedBeforeChange)
            {
                var ids = requestedIds.ToList();
                var query = CreateFilteredQuery(scope, filter, createForm(ids)).Select(item => item.ID);
                if (isExecutedBeforeChange)
                    query.ToList();
                change(ids);
                var result = query.ToList();
                return result.ToHashSet().SetEquals(requestedIds) ? "requested records" : $"{result.Count} records";
            }

            var report =
                from form in forms
                from change in changes
                select $"{form.Name}, {change.Name}"
                    + $" before the first execution: {readAfterChange(form.Create, change.Change, isExecutedBeforeChange: false)}"
                    + $", between the executions: {readAfterChange(form.Create, change.Change, isExecutedBeforeChange: true)}";
            var expected =
                from form in forms
                from change in changes
                select $"{form.Name}, {change.Name} before the first execution: requested records, between the executions: requested records";
            string differences = string.Join(Environment.NewLine, report.Except(expected));
            Assert.AreEqual("", differences, differences);
        }

        [TestMethod]
        [DataRow("Filter", 1)]
        [DataRow("Filter", 3)]
        [DataRow("Filter", LargeIdListSize)]
        [DataRow("Query(ids)", 1)]
        [DataRow("Query(ids)", 3)]
        [DataRow("Query(ids)", LargeIdListSize)]
        [DataRow("Query(items)", 1)]
        [DataRow("Query(items)", 3)]
        [DataRow("Query(items)", LargeIdListSize)]
        public void LaterSaveDoesNotChangeIdsFromDatabaseQuery(string filter, int idCount)
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            var requestedIds = CreateIds(idCount);
            Guid otherId = ReplaceRecords(scope, requestedIds);
            var idsQuery = repository.Query(item => item.GuidProperty != null).Select(item => item.ID);

            var query = CreateFilteredQuery(scope, filter, idsQuery).Select(item => item.ID);

            var records = repository.Load();
            foreach (var record in records)
                record.GuidProperty = record.GuidProperty == null ? record.ID : null;
            repository.Update(records);
            CollectionAssert.AreEquivalent(new[] { otherId }, idsQuery.ToList(), "The save should change the result of the query of the IDs.");
            CollectionAssert.AreEquivalent(requestedIds, query.ToList(), "The filter should use the IDs from the time when it was created.");
        }

#if !RHETOS_EF6
        [TestMethod]
        [DataRow("Filter")]
        [DataRow("Query(ids)")]
        [DataRow("Query(items)")]
        [DataRow("In")]
        [DataRow("NotIn")]
        [DataRow("In on nullable property")]
        [DataRow("OrmUtility.WhereContains")]
        public void BuildingFilterSendsNothing(string filter)
        {
            var sqlLog = new SqlExecuterLog();
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder
                .ConfigureSqlExecuterMonitor(sqlLog)
                .ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var ids = CreateIds(LargeIdListSize);
            Guid otherId = ReplaceRecords(scope, ids);
            sqlLog.Clear();
            entityFrameworkLog.Clear();

            var query = CreateFilteredQuery(scope, filter, ids);

            Assert.AreEqual("", string.Join(Environment.NewLine, sqlLog.Concat(entityFrameworkLog)));
            CollectionAssert.AreEquivalent(
                filter == "NotIn" ? [otherId] : ids,
                query.Select(item => item.ID).ToList(),
                "The query should return the requested records when it is executed.");
        }

        /// <summary>
        /// These filters keep a reference to the given list, the same as a LINQ query with Contains.
        /// The changes are seen even if they move the size of the list over the limit where the IDs are sent to the database in a different way.
        /// </summary>
        [TestMethod]
        [DataRow("In")]
        [DataRow("NotIn")]
        [DataRow("OrmUtility.WhereContains")]
        public void ReferencedListIsReadOnEachExecution(string filter)
        {
            using var scope = TestScope.Create();
            var storedIds = CreateIds(LargeIdListSize + 50);
            Guid otherId = ReplaceRecords(scope, storedIds);

            var ids = storedIds.ToList();
            var query = CreateFilteredQuery(scope, filter, ids).Select(item => item.ID);

            void AssertResultMatchesList(string message) =>
                CollectionAssert.AreEquivalent(
                    filter == "NotIn" ? storedIds.Except(ids).Append(otherId).ToList() : ids,
                    query.ToList(),
                    message);

            ids.RemoveRange(0, 100);
            AssertResultMatchesList("IDs removed before the first execution.");

            ids.AddRange(storedIds.Take(90));
            AssertResultMatchesList("IDs added between the executions.");

            ids.RemoveRange(0, 95);
            AssertResultMatchesList("IDs removed between the executions.");
        }

        [TestMethod]
        [DataRow("In")]
        [DataRow("NotIn")]
        [DataRow("In on nullable property")]
        public void IdsFromDatabaseQueryStayInSql(string filter)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            var requestedIds = CreateIds(LargeIdListSize);
            Guid otherId = ReplaceRecords(scope, requestedIds);
            var idsQuery = repository.Query(item => item.GuidProperty != null).Select(item => item.ID);
            entityFrameworkLog.Clear();

            var actualIds = CreateFilteredQuery(scope, filter, idsQuery).Select(item => item.ID).ToList();

            CollectionAssert.AreEquivalent(filter == "NotIn" ? [otherId] : requestedIds, actualIds);
            string sql = entityFrameworkLog.Single();
            Assert.IsFalse(sql.Contains('@'), $"The command should not have any parameters: {sql}");
        }

        [TestMethod]
        [DataRow(3)]
        [DataRow(LargeIdListSize)]
        public void LoadReadsIdsFromDatabaseQuery(int idCount)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            var requestedIds = CreateIds(idCount);
            ReplaceRecords(scope, requestedIds);
            entityFrameworkLog.Clear();

            var loaded = repository.Load(repository.Query(item => item.GuidProperty != null).Select(item => item.ID));

            CollectionAssert.AreEquivalent(requestedIds, loaded.Select(item => item.ID).ToList());
            Assert.AreEqual(2, entityFrameworkLog.Count, "One command reads the IDs, and one reads the records.");
        }
#endif

        private static IQueryable<Common.Queryable.Test12_Entity1> CreateFilteredQuery(IUnitOfWorkScope scope, string filter, IEnumerable<Guid> ids)
        {
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            return filter switch
            {
                "Filter" => repository.Filter(repository.Query(), ids),
                "Query(ids)" => repository.Query(ids),
                "Query(items)" => repository.Query(ids.Select(id => new Test12.Entity1 { ID = id })),
                "In" => repository.Query(new FilterCriteria(nameof(Test12.Entity1.ID), "In", ids)),
                "NotIn" => repository.Query(new FilterCriteria(nameof(Test12.Entity1.ID), "NotIn", ids)),
                "In on nullable property" => repository.Query(new FilterCriteria(nameof(Test12.Entity1.GuidProperty), "In", ids)),
                "OrmUtility.WhereContains" => scope.Resolve<IOrmUtility>().WhereContains(repository.Query(), (List<Guid>)ids, item => item.ID),
                _ => throw new ArgumentException(filter),
            };
        }

        private static List<Guid> CreateIds(int count) => Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        /// <summary>
        /// Deletes all Test12.Entity1 records, and inserts a record for each ID, with the same value in GuidProperty,
        /// and one other record without GuidProperty. Returns the ID of the other record.
        /// </summary>
        private static Guid ReplaceRecords(IUnitOfWorkScope scope, List<Guid> ids)
        {
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            repository.Delete(repository.Load());
            var otherRecord = new Test12.Entity1 { ID = Guid.NewGuid() };
            repository.Insert(ids.Select(id => new Test12.Entity1 { ID = id, GuidProperty = id }).Append(otherRecord).ToList());
            return otherRecord.ID;
        }

        //=======================================================================

#if RHETOS_MSSQL
        private const string InSql = "in the SQL";
        private const string InSqlAsLiterals = "in the SQL as literals";
        private const string Read = "read";

        /// <summary>
        /// The generic filter In uses the IDs in each form the same as a plain LINQ Contains: it does not load the IDs from a database query.
        /// The repository method Filter reads the IDs in any form.
        /// </summary>
        [TestMethod]
        [DataRow(3)]
        [DataRow(LargeIdListSize)]
        public void IdsInEachFormAreReadOrAddedToSql(int idCount)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            var dbContext = scope.Resolve<Common.EntityFrameworkContext>();
            var list = CreateIds(idCount);
            ReplaceRecords(scope, list);

            const string recordsSql = "FROM Test12.Entity1 WHERE GuidProperty IS NOT NULL";
            var records = repository.Query(item => item.GuidProperty != null);
            var query = records.Select(item => item.ID);
            var compiledQuery = EF.CompileQuery((Common.EntityFrameworkContext context) =>
                context.Set<Common.Queryable.Test12_Entity1>().Where(item => item.GuidProperty != null).Select(item => item.ID));
            records.AsTracking().Load(); // For DbSet.Local.

            var forms = new (string Name, object Ids, string Contains)[]
            {
                ("query", query, InSql),
                ("query cast to IEnumerable", (IEnumerable<Guid>)query, InSql),
                ("query.AsEnumerable()", query.AsEnumerable(), InSql),
                ("query from an object property", new { Ids = (object)query }.Ids, InSql),
                ("query from an IEnumerable property", new { Ids = (IEnumerable<Guid>)query }.Ids, InSql),
                ("query.Distinct()", query.Distinct(), InSql),
                ("query.Where().OrderBy()", query.Where(id => id != Guid.Empty).OrderBy(id => id), InSql),
                ("query.Union(query)", query.Union(query), InSql),
                ("query.Concat(query)", query.Concat(query), InSql),
                ("query of nullable IDs", records.Select(item => item.GuidProperty), InSql),
                ("query.GroupBy() key", records.GroupBy(item => item.ID).Select(group => group.Key), InSql),
                ("query with join", from record in records join other in repository.Query() on record.ID equals other.ID select record.ID, InSql),
                ("SqlQueryRaw", dbContext.Database.SqlQueryRaw<Guid>("SELECT ID AS Value " + recordsSql), InSql),
                ("FromSqlRaw().Select()", dbContext.Set<Common.Queryable.Test12_Entity1>().FromSqlRaw("SELECT * " + recordsSql).Select(item => item.ID), InSql),
                ("query with AsNoTracking and TagWith", records.AsNoTracking().TagWith("tag").Select(item => item.ID), InSql),
                ("query.AsEnumerable().Select()", records.AsEnumerable().Select(item => item.ID), Read),
                ("query.AsEnumerable().Distinct()", query.AsEnumerable().Distinct(), Read),
                ("query.AsEnumerable().Where()", query.AsEnumerable().Where(id => id != Guid.Empty), Read),
                ("Enumerable.Concat(query, list)", Enumerable.Concat(query, list), Read),
                ("iterator method over a query", IterateIds(query), Read),
                ("custom class over a query", new IdSequence(query), Read),
                ("list.AsParallel()", list.AsParallel(), Read),
                ("compiled query", compiledQuery(dbContext), Read),
                ("DbSet.Local.Select()", dbContext.Set<Common.Queryable.Test12_Entity1>().Local.Select(item => item.ID), Read),
                ("List", list, Read),
                ("array", list.ToArray(), Read),
                ("HashSet", list.ToHashSet(), Read),
                ("ReadOnlyCollection", list.AsReadOnly(), Read),
                ("ImmutableHashSet", list.ToImmutableHashSet(), Read),
                ("list.Distinct()", list.Distinct(), Read),
                ("list.Select()", list.Select(id => id), Read),
                ("list.AsQueryable()", list.AsQueryable(), InSqlAsLiterals),
                ("list.AsQueryable().Where()", list.AsQueryable().Where(id => id != Guid.Empty), InSqlAsLiterals),
            };

            string DescribeExecution(IQueryable<Common.Queryable.Test12_Entity1> filteredQuery)
            {
                int count = filteredQuery.Count();
                return $"{SummarizeIdsInSql(entityFrameworkLog.Last())}, {count} records"; // The last command, because the IDs may be read by a separate query before it.
            }

            TestUtility.AssertAreEqualByLine(
                string.Join(Environment.NewLine, forms.Select(form =>
                    $"{form.Name}: LINQ Contains: {form.Contains}, {idCount} records; In: {form.Contains}, {idCount} records; Filter: {Read}, {idCount} records")),
                string.Join(Environment.NewLine, forms.Select(form =>
                    $"{form.Name}: LINQ Contains: {DescribeExecution(CreateLinqContains(repository.Query(), form.Ids))}"
                        + $"; In: {DescribeExecution(CreateInFilter(repository, form.Ids))}"
                        + $"; Filter: {DescribeExecution(repository.Filter(repository.Query(), GetNotNullableIds(form.Ids)))}")));
        }

        /// <summary>
        /// The repository method Filter only reads the IDs, so they may be from any DbContext.
        /// </summary>
        [TestMethod]
        public void IdsFromQueryOfAnotherDbContext()
        {
            using var scope = TestScope.Create();
            using var otherScope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Source;
            var otherRepository = otherScope.Resolve<Common.DomRepository>().Test10.Source;
            var ids = otherRepository.Query().Select(item => item.ID);

            Assert.AreEqual(ids.Count(), repository.Filter(repository.Query(), ids).Count());

            var inQuery = repository.Query(new FilterCriteria(nameof(Test10.Source.ID), "In", ids));
            TestUtility.ShouldFail<InvalidOperationException>(() => inQuery.Count(), "Cannot use multiple context instances");
        }

        private static IQueryable<Common.Queryable.Test12_Entity1> CreateLinqContains(IQueryable<Common.Queryable.Test12_Entity1> query, object ids)
        {
            if (ids is IEnumerable<Guid?> nullableIds)
                return query.Where(item => nullableIds.Contains(item.GuidProperty));

            var notNullableIds = (IEnumerable<Guid>)ids;
            return query.Where(item => notNullableIds.Contains(item.ID));
        }

        private static IQueryable<Common.Queryable.Test12_Entity1> CreateInFilter(Test12.Repositories.Entity1_Repository repository, object ids) =>
            repository.Query(new FilterCriteria(ids is IEnumerable<Guid?> ? nameof(Test12.Entity1.GuidProperty) : nameof(Test12.Entity1.ID), "In", ids));

        private static IEnumerable<Guid> GetNotNullableIds(object ids) =>
            ids is IQueryable<Guid?> nullableIds ? nullableIds.Select(id => id.Value) : (IEnumerable<Guid>)ids;

        /// <summary>
        /// Describes how the filtered query gets the IDs. If they were read, they are in the parameters.
        /// </summary>
        private static string SummarizeIdsInSql(string sql) =>
            Regex.IsMatch(sql, @"IN \(@|OPENJSON") || FilterByIdsTest.FindIdLists(sql).Count > 0 ? Read
            : Regex.IsMatch(sql, @"IN \('|VALUES") ? InSqlAsLiterals
            : Regex.IsMatch(sql, @"(IN|EXISTS) \(\s*SELECT") ? InSql
            : $"unexpected SQL: {sql.ReplaceLineEndings(" ")}";

        private static IEnumerable<Guid> IterateIds(IEnumerable<Guid> ids)
        {
            foreach (Guid id in ids)
                yield return id;
        }

        private sealed class IdSequence(IEnumerable<Guid> ids) : IEnumerable<Guid>
        {
            public IEnumerator<Guid> GetEnumerator() => ids.GetEnumerator();
            System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>
        /// The query of a large ID list belongs to the DbContext of the unit of work that created the filter.
        /// </summary>
        [TestMethod]
        public void LargeIdListOnAnotherDbContextFails()
        {
            using var scope = TestScope.Create();
            using var otherScope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test12.Entity1;
            var otherQuery = otherScope.Resolve<Common.DomRepository>().Test12.Entity1.Query();
            var ids = CreateIds(LargeIdListSize);

            Assert.AreEqual(0, repository.Filter(otherQuery, ids.Skip(1).ToList()).Count(), "A small list does not need a query.");

            var largeListQuery = repository.Filter(otherQuery, ids);
            TestUtility.ShouldFail<InvalidOperationException>(() => largeListQuery.Count(), "Cannot use multiple context instances");
        }

        /// <summary>
        /// The application may register its own DbContext in the Rhetos container, for its own components.
        /// </summary>
        [TestMethod]
        [DataRow("Load(ids)", LargeIdListSize - 1)]
        [DataRow("Load(ids)", LargeIdListSize)]
        [DataRow("Filter", LargeIdListSize - 1)]
        [DataRow("Filter", LargeIdListSize)]
        [DataRow("Query(ids)", LargeIdListSize - 1)]
        [DataRow("Query(ids)", LargeIdListSize)]
        [DataRow("In", LargeIdListSize - 1)]
        [DataRow("In", LargeIdListSize)]
        public void ApplicationRegistersItsOwnDbContext(string filter, int idCount)
        {
            using var scope = TestScope.Create(builder => builder.RegisterType<ApplicationDbContext>().As<DbContext>().InstancePerLifetimeScope());
            var ids = CreateIds(idCount);
            ReplaceRecords(scope, ids);

            var actualIds = filter == "Load(ids)"
                ? scope.Resolve<Common.DomRepository>().Test12.Entity1.Load(ids).Select(item => item.ID).ToList()
                : CreateFilteredQuery(scope, filter, ids).Select(item => item.ID).ToList();

            CollectionAssert.AreEquivalent(ids, actualIds);
            Assert.IsInstanceOfType<ApplicationDbContext>(scope.Resolve<DbContext>());
        }

        /// <summary>
        /// For example, to create the context with other options.
        /// </summary>
        [TestMethod]
        [DataRow(LargeIdListSize - 1)]
        [DataRow(LargeIdListSize)]
        public void ApplicationReplacesEntityFrameworkContextRegistration(int idCount)
        {
            using var scope = TestScope.Create(builder => builder.RegisterType<Common.EntityFrameworkContext>()
                .As<Common.EntityFrameworkContext>()
                .As<DbContext>()
                .InstancePerLifetimeScope());
            var ids = CreateIds(idCount);
            ReplaceRecords(scope, ids);

            CollectionAssert.AreEquivalent(ids, scope.Resolve<Common.DomRepository>().Test12.Entity1.Load(ids).Select(item => item.ID).ToList());
        }

        private sealed class ApplicationDbContext : DbContext
        {
            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) => optionsBuilder.UseSqlServer();
        }

        /// <summary>
        /// Each scope reads its own list, while the other scopes execute the same SQL text with other lists.
        /// </summary>
        [TestMethod]
        public void LargeIdListsInConcurrentScopes()
        {
            const int scopeCount = 8;
            const int executionsPerScope = 20;
            using var barrier = new Barrier(scopeCount);

            // The records in Test10.Source are constants in the view (i = 1 and i = 2), so the scopes do not wait for each other's locks.
            // Each scope requests the records by the bits of its index: none, the first one, the second one, or both.
            string ReadInConcurrentScope(int scopeIndex)
            {
                using var scope = TestScope.Create();
                var repository = scope.Resolve<Common.DomRepository>().Test10.Source;
                var ids = repository.Load()
                    .Where(record => (record.i & scopeIndex) != 0)
                    .Select(record => record.ID)
                    .Concat(CreateIds(LargeIdListSize))
                    .ToList();
                var query = repository.Filter(repository.Query(), ids).Select(item => item.i).OrderBy(i => i);

                Assert.IsTrue(barrier.SignalAndWait(TimeSpan.FromMinutes(1)), "All scopes should be ready at the same time.");
                var results = Enumerable.Range(0, executionsPerScope).Select(_ => string.Join(", ", query.ToList())).ToList();
                return $"Scope {scopeIndex}: {string.Join("; ", results.Distinct())}";
            }

            // Each task needs its own thread, because it waits for the others.
            var tasks = Enumerable.Range(0, scopeCount)
                .Select(scopeIndex => Task.Factory.StartNew(
                    () => ReadInConcurrentScope(scopeIndex),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default))
                .ToArray();
            Task.WaitAll(tasks);

            var expectedRecords = new[] { "", "1", "2", "1, 2" };
            TestUtility.AssertAreEqualByLine(
                string.Join(Environment.NewLine, Enumerable.Range(0, scopeCount).Select(scopeIndex => $"Scope {scopeIndex}: {expectedRecords[scopeIndex % 4]}")),
                string.Join(Environment.NewLine, tasks.Select(task => task.Result)));
        }
#endif
    }
}
