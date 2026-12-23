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

using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.Extensibility;
using Rhetos.Persistence;
using Rhetos.Processing;
using Rhetos.Processing.DefaultCommands;
using Rhetos.TestCommon;
using Rhetos.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
#if RHETOS_MSSQL
using Microsoft.EntityFrameworkCore;
#endif

namespace CommonConcepts.Test
{
    /// <summary>
    /// Filtering by a list of IDs, see OrmRepositoryBase.Filter(query, ids).
    /// EF6 filters large ID lists by inserting the IDs into the Common.FilterId table.
    /// EF Core does not use the table: on SQL Server it inserts each large ID list into its own temporary table #RhetosIdList...,
    /// on PostgreSQL it sends the ID list as query parameters.
    /// </summary>
    [TestClass]
    public class FilterByIdsTest
    {
        /// <summary>
        /// The smallest ID list that EF6 filters by the Common.FilterId table,
        /// and that EF Core on SQL Server inserts into a temporary table.
        /// </summary>
        private const int LargeIdListSize = 200;

        /// <summary>
        /// The beginning of the name of each temporary table where EF Core on SQL Server inserts a large ID list. The rest of the name is generated for each list.
        /// </summary>
        private const string IdListTable = "#RhetosIdList";

        //=======================================================================
        // Common.FilterId table usage on each code path that filters by IDs:

        [TestMethod]
        public void LargeIdList_RepositoryFilter()
        {
            var records = CreateTest10SimpleRecords(LargeIdListSize);
            var ids = records.Select(record => record.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => ReplaceTest10SimpleRecords(scope, records),
                act: scope =>
                {
                    var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
                    Assert.AreEqual(ids.Count, repository.Filter(repository.Query(), ids).Count());
                });
        }

        [TestMethod]
        public void LargeIdList_RepositoryQuery()
        {
            var records = CreateTest10SimpleRecords(LargeIdListSize);
            var ids = records.Select(record => record.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => ReplaceTest10SimpleRecords(scope, records),
                act: scope => Assert.AreEqual(ids.Count, scope.Resolve<Common.DomRepository>().Test10.Simple.Query(ids).Count()));
        }

        [TestMethod]
        public void LargeIdList_GenericRepositoryQuery()
        {
            var records = CreateTest10SimpleRecords(LargeIdListSize);
            var ids = records.Select(record => record.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => ReplaceTest10SimpleRecords(scope, records),
                act: scope => Assert.AreEqual(ids.Count, scope.Resolve<GenericRepository<Test10.Simple>>().Query(ids).Count()));
        }

        [TestMethod]
        public void LargeIdList_GenericRepositoryFilterInMemoryItems()
        {
            // GenericRepository filters in-memory items with the repository's queryable Filter method, on an in-memory query.
            var items = Enumerable.Range(0, LargeIdListSize + 1)
                .Select(index => new Common.Queryable.Test10_Simple { ID = Guid.NewGuid(), i = index })
                .ToList();
            var ids = items.Take(LargeIdListSize).Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                act: scope =>
                {
                    var filtered = scope.Resolve<GenericRepository<Test10.Simple>>().Filter(items, ids);
                    CollectionAssert.AreEqual(ids, filtered.Select(item => item.ID).ToList());
                },
                inMemoryQuery: true);
        }

        [TestMethod]
        public void LargeIdList_SaveLoadOldItems()
        {
            // ModificationTimeOf loads the old items' properties on save.
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestAuditable.Simple2 { ID = Guid.NewGuid(), Name = "n" + index })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestAuditable.Simple2.Insert(items),
                act: scope =>
                {
                    foreach (var item in items)
                        item.Name += "x";
                    var repository = scope.Resolve<Common.DomRepository>().TestAuditable.Simple2;
                    repository.Update(items);
                    Assert.AreEqual(ids.Count, repository.Load(ids).Count(item => item.Name.EndsWith('x')));
                });
        }

        [TestMethod]
        public void LargeIdList_InvalidData()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestInvalidData.Simple2 { ID = Guid.NewGuid(), Name = "x" + index })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                act: scope =>
                {
                    var repository = scope.Resolve<Common.DomRepository>().TestInvalidData.Simple2;
                    repository.Insert(items);
                    Assert.AreEqual(ids.Count, repository.Load(ids).Length);
                });
        }

        [TestMethod]
        public void LargeIdList_InvalidDataMessageParameters()
        {
            // Each name contains "c", which is invalid data with message parameters (name, name length).
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestInvalidData.Simple2 { ID = Guid.NewGuid(), Name = "xc" + index.ToString("000") })
                .ToList();
            AssertIdListTableUsedByProvider(
                act: scope => TestUtility.ShouldFail<UserException>(
                    () => scope.Resolve<Common.DomRepository>().TestInvalidData.Simple2.Insert(items),
                    "Contains C (xc", ", 5)"));
        }

        [TestMethod]
        public void LargeIdList_LockItems()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestLockItems.Simple { ID = Guid.NewGuid(), Name = "n" + index, Count = 0 })
                .ToList();
            var lockedItem = items.Last();
            lockedItem.Name = "lock";
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestLockItems.Simple.Insert(items),
                act: scope =>
                {
                    foreach (var item in items)
                        item.Count++;
                    TestUtility.ShouldFail<UserException>(
                        () => scope.Resolve<Common.DomRepository>().TestLockItems.Simple.Update(items),
                        "[Test] Name contains lock mark.", lockedItem.ID.ToString());
                });
        }

        [TestMethod]
        public void LargeIdList_LockItemsExceptProperties()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestLockItems.Simple2 { ID = Guid.NewGuid(), Name = "n" + index, Count = 0 })
                .ToList();
            var lockedItem = items.Last();
            lockedItem.Name = "LockExceptName";
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestLockItems.Simple2.Insert(items),
                act: scope =>
                {
                    foreach (var item in items)
                        item.Count++;
                    TestUtility.ShouldFail<UserException>(
                        () => scope.Resolve<Common.DomRepository>().TestLockItems.Simple2.Update(items),
                        "The record is locked except the Name property.", lockedItem.ID.ToString());
                });
        }

        [TestMethod]
        public void LargeIdList_LockProperty()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestLockItems.Simple2 { ID = Guid.NewGuid(), Name = "n" + index, Count = 0 })
                .ToList();
            var lockedItem = items.Last();
            lockedItem.Count = -1;
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestLockItems.Simple2.Insert(items),
                act: scope =>
                {
                    foreach (var item in items)
                        item.Name += "x";
                    TestUtility.ShouldFail<UserException>(
                        () => scope.Resolve<Common.DomRepository>().TestLockItems.Simple2.Update(items),
                        "Name is locked if count negative.", lockedItem.ID.ToString());
                });
        }

        [TestMethod]
        public void LargeIdList_PolymorphicFilterSubtype()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestPolymorphic.Simple1 { ID = Guid.NewGuid(), Name = "n" + index, Days = index })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestPolymorphic.Simple1.Insert(items),
                act: scope =>
                {
                    var filter = new FilterSubtype { Ids = ids, Subtype = typeof(TestPolymorphic.Simple1).FullName, ImplementationName = "" };
                    var loaded = scope.Resolve<Common.DomRepository>().TestPolymorphic.SimpleBase.Load(filter);
                    CollectionAssert.AreEquivalent(ids, loaded.Select(item => item.ID).ToList());
                });
        }

        [TestMethod]
        public void LargeIdList_SaveCommandRowPermissions()
        {
            // The write row permissions of SimpleRP allow values from 500 to 3500.
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestRowPermissions.SimpleRP { ID = Guid.NewGuid(), value = 1000 })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope => scope.Resolve<Common.DomRepository>().TestRowPermissions.SimpleRP.Insert(items),
                act: scope =>
                {
                    foreach (var item in items)
                        item.value++;
                    ExecuteSaveCommand(scope, new SaveEntityCommandInfo { Entity = typeof(TestRowPermissions.SimpleRP).FullName, DataToUpdate = items.ToArray() });
                    Assert.AreEqual(ids.Count, scope.Resolve<Common.DomRepository>().TestRowPermissions.SimpleRP.Load(ids).Count(item => item.value == 1001));
                });
        }

        [TestMethod]
        public void LargeIdList_SaveCommandMissingItems()
        {
            var nonexistentItems = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestRowPermissions.SimpleRP { ID = Guid.NewGuid(), value = 1000 })
                .ToArray();
            AssertIdListTableUsedByProvider(
                act: scope => TestUtility.ShouldFail<ClientException>(
                    () => ExecuteSaveCommand(scope, new SaveEntityCommandInfo { Entity = typeof(TestRowPermissions.SimpleRP).FullName, DataToUpdate = nonexistentItems }),
                    "Updating a record that does not exist in database."));
        }

        [TestMethod]
        public void LargeIdList_ChangesOnReferenced()
        {
            var parent = new TestChangesOnReferenced.Parent { ID = Guid.NewGuid(), Name = "p" };
            var poly = new TestChangesOnReferenced.ImplementationSimple { ID = Guid.NewGuid(), Name = "s" };
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestChangesOnReferenced.Tested { ID = Guid.NewGuid(), Name = "t", ParentID = parent.ID, PolyID = poly.ID })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                arrange: scope =>
                {
                    var test = scope.Resolve<Common.DomRepository>().TestChangesOnReferenced;
                    test.Parent.Insert(parent);
                    test.ImplementationSimple.Insert(poly);
                    test.Tested.Insert(items);
                },
                act: scope =>
                {
                    foreach (var item in items)
                        item.Name = "tx";
                    var test = scope.Resolve<Common.DomRepository>().TestChangesOnReferenced;
                    test.Tested.Update(items);
                    var computed = test.TestedInfo.Load(ids);
                    Assert.AreEqual(ids.Count, computed.Length);
                    Assert.AreEqual("tx-p-s", TestUtility.DumpSorted(computed.Select(item => item.Info).Distinct()));
                });
        }

        /// <summary>
        /// Executes <paramref name="arrange"/> and then <paramref name="act"/> in one transaction, and asserts that
        /// <paramref name="act"/> used the Common.FilterId table on EF6, but not on EF Core,
        /// and that on EF Core with SQL Server it inserted the IDs into a temporary table #RhetosIdList...,
        /// unless the IDs filter an in-memory query (<paramref name="inMemoryQuery"/>).
        /// The Common.FilterId usage is detected by the SQL commands executed by Rhetos and by the table's row count,
        /// since the inserted IDs are deleted only when the transaction is committed.
        /// </summary>
        private static void AssertIdListTableUsedByProvider(Action<IUnitOfWorkScope> act, Action<IUnitOfWorkScope> arrange = null, bool inMemoryQuery = false)
        {
            string filterIdTable = typeof(Common.FilterId).FullName;
            var sqlLog = new SqlExecuterLog();
            using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
            var filterIdRepository = scope.Resolve<Common.DomRepository>().Common.FilterId;

            arrange?.Invoke(scope);
            int rowCountBefore = filterIdRepository.Query().Count();
            sqlLog.Clear();

            act(scope);

            var filterIdUsage = (
                SqlCommands: sqlLog.Count(sql => sql.Contains(filterIdTable, StringComparison.OrdinalIgnoreCase)),
                RowsAdded: filterIdRepository.Query().Count() - rowCountBefore);
            Console.WriteLine($"{filterIdTable} usage: {filterIdUsage}");
#if RHETOS_EF6
            Assert.IsTrue(filterIdUsage.SqlCommands > 0 && filterIdUsage.RowsAdded > 0,
                $"EF6 is expected to filter large ID lists by the {filterIdTable} table. Actual usage: {filterIdUsage}.");
#else
            Assert.AreEqual((0, 0), filterIdUsage,
                $"EF Core is expected to filter large ID lists without the {filterIdTable} table. Usage: (SQL commands, rows added).");
#endif
#if RHETOS_MSSQL
            int idListInserts = sqlLog.Count(sql => sql.Contains("INSERT INTO " + IdListTable, StringComparison.Ordinal));
            Console.WriteLine($"{IdListTable} inserts: {idListInserts}");
            if (inMemoryQuery)
                Assert.AreEqual(0, idListInserts, $"An in-memory query is expected to filter by the ID list without a temporary table {IdListTable}.");
            else
                Assert.IsTrue(idListInserts > 0, $"EF Core on SQL Server is expected to insert large ID lists into temporary tables {IdListTable}.");
#endif
        }

        private static void ExecuteSaveCommand(IUnitOfWorkScope scope, SaveEntityCommandInfo saveInfo)
        {
            var commands = scope.Resolve<IPluginsContainer<ICommandImplementation>>();
            commands.GetImplementations(saveInfo.GetType()).Single().Execute(saveInfo);
        }

        //=======================================================================
        // Results for different list sizes, including the limits of the ID list translation on EF Core with SQL Server:
        // The ID filters (Filter, Query(ids), and Load(ids)) and the generic In filter on ID and reference properties
        // insert a list of 200 or more IDs into a new temporary table #RhetosIdList..., and filter by a subquery on that table.
        // A smaller list keeps EF Core's default translation: SQL Server allows 2100 parameters per command, and EF Core sends one parameter per ID
        // while the command has at most 2098 parameters in total (including other query parameters), otherwise it sends the IDs in a single JSON parameter.

        [TestMethod]
        [DataRow(0)]
        [DataRow(1)]
        [DataRow(199)]
        [DataRow(200)]
        [DataRow(2097)]
        [DataRow(2099)]
        [DataRow(10000)]
        public void FilterByIdsResults(int idCount)
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;

            var requestedRecords = CreateTest10SimpleRecords(idCount);
            var storedRecords = requestedRecords
                .Where(record => record.i % 3 != 2) // Every third requested ID does not exist in the database.
                .Append(new Test10.Simple { ID = Guid.NewGuid(), i = idCount }) // The stored record that is not requested.
                .ToList();
            ReplaceTest10SimpleRecords(scope, storedRecords);

            var ids = requestedRecords.Select(record => record.ID).ToList();
            var expected = storedRecords.Select(record => record.i).Where(i => i < idCount).ToList();

            CollectionAssert.AreEqual(
                expected,
                repository.Filter(repository.Query(), ids).Select(item => item.i).OrderBy(i => i).ToList(),
                "Filter by IDs.");

            int minI = idCount / 4;
            CollectionAssert.AreEqual(
                expected.Where(i => i >= minI).ToList(),
                repository.Filter(repository.Query().Where(item => item.i >= minI), ids).Select(item => item.i).OrderBy(i => i).ToList(),
                "Filter by IDs, with an additional query parameter.");

            CollectionAssert.AreEqual(
                expected,
                repository.Load(ids).Select(item => item.i).OrderBy(i => i).ToList(),
                "Load by IDs.");
        }

        [TestMethod]
        public void LoadByIdsWithDuplicates()
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(600);
            ReplaceTest10SimpleRecords(scope, records);

            // The first and the last ID in the list are the same.
            var ids = records.Append(records[0]).Select(record => record.ID).ToList();

            CollectionAssert.AreEqual(
                records.Select(record => record.i).ToList(),
                repository.Load(ids).Select(item => item.i).OrderBy(i => i).ToList());
        }

        [TestMethod]
        public void TwoLargeIdListsInOneQuery()
        {
            var sqlLog = new SqlExecuterLog();
            using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(4);
            ReplaceTest10SimpleRecords(scope, records);

            var ids1 = CreateIdList(records.Take(2), LargeIdListSize);
            var ids2 = CreateIdList(records.Skip(1).Take(2), LargeIdListSize + 100);
            var query = repository.Filter(repository.Filter(repository.Query(), ids1), ids2);

            Assert.AreEqual("1", TestUtility.DumpSorted(query.Select(item => item.i).ToList()));
#if RHETOS_MSSQL
            Assert.AreEqual($"{ids1.Count}, {ids2.Count}", SummarizeIdListTables(scope, sqlLog));
#endif
        }

        [TestMethod]
        public void LargeIdListQueryAfterLaterList()
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(4);
            ReplaceTest10SimpleRecords(scope, records);

            var query1 = repository.Filter(repository.Query(), CreateIdList(records.Take(2), LargeIdListSize)).Select(item => item.i);
            var query2 = repository.Filter(repository.Query(), CreateIdList(records.Skip(2), LargeIdListSize)).Select(item => item.i);

            Assert.AreEqual("0, 1", TestUtility.DumpSorted(query1.ToList()), "The query of the first list, after the second list.");
            Assert.AreEqual("2, 3", TestUtility.DumpSorted(query2.ToList()), "The query of the second list.");
            Assert.AreEqual("0, 1", TestUtility.DumpSorted(query1.ToList()), "The query of the first list, second execution.");
        }

        /// <summary>
        /// Some repositories do not allow reading without a filter, but loading no records is allowed.
        /// </summary>
        [TestMethod]
        public void LoadEmptyIdListDoesNotCreateQuery()
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Common.MyClaim;

            TestUtility.ShouldFail<UserException>(() => repository.Query(), "Reading Common.MyClaim without filter is not permitted");
            Assert.AreEqual(0, repository.Load(new List<Guid>()).Length);
        }

        /// <summary>
        /// Returns a list of <paramref name="count"/> IDs: the IDs of the given records, and random IDs that do not exist in the database.
        /// </summary>
        private static List<Guid> CreateIdList(IEnumerable<Test10.Simple> records, int count)
        {
            return records.Concat(CreateTest10SimpleRecords(count)).Take(count).Select(record => record.ID).ToList();
        }

        /// <summary>
        /// Returns new Test10.Simple records with unique IDs, where property 'i' is the record's index.
        /// </summary>
        private static List<Test10.Simple> CreateTest10SimpleRecords(int count)
        {
            return Enumerable.Range(0, count).Select(index => new Test10.Simple { ID = Guid.NewGuid(), i = index }).ToList();
        }

        /// <summary>
        /// Deletes all Test10.Simple records, and inserts the given records with plain SQL, for performance.
        /// </summary>
        private static void ReplaceTest10SimpleRecords(IUnitOfWorkScope scope, IEnumerable<Test10.Simple> records)
        {
            const int maxRowsPerInsert = 1000; // SQL Server limit for INSERT ... VALUES.
            var sqlUtility = scope.Resolve<ISqlUtility>();
            var insertCommands = records.Chunk(maxRowsPerInsert)
                .Select(chunk => "INSERT INTO Test10.Simple (ID, i) VALUES "
                    + string.Join(", ", chunk.Select(record => $"({sqlUtility.QuoteGuid(record.ID)}, {record.i})"))
                    + ";");
            scope.Resolve<ISqlExecuter>().ExecuteSql(insertCommands.Prepend("DELETE FROM Test10.Simple;"));
        }

        //=======================================================================

#if RHETOS_MSSQL
        [TestMethod]
        public void FilterByIdsSqlShape()
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;

            var tests = new (int IdCount, string LinqContainsShape, string RhetosFilterShape)[]
            {
                (199, "IN (200 parameters)", "IN (200 parameters)"), // EF Core pads the parameter list to a multiple of 50 in this range.
                (200, "IN (200 parameters)", IdListTable), // The smallest list that the Rhetos filters insert into the temporary table.
                (2099, "OPENJSON", IdListTable), // Above EF Core's limit of 2098 parameters.
            };

            // The LINQ Contains query is a control query, with EF Core's default translation of the ID list.
            var queries = new (string Name, Func<List<Guid>, IQueryable<Common.Queryable.Test10_Simple>> Create, bool IsControlQuery)[]
            {
                ("LINQ Contains", ids => repository.Query().Where(item => ids.Contains(item.ID)), true),
                ("generic In", ids => repository.Query(new FilterCriteria("ID", "In", ids)), false),
                ("Filter", ids => repository.Filter(repository.Query(), ids), false),
                ("Query(ids)", ids => repository.Query(ids), false),
            };

            var expectedReport = tests.SelectMany(test => queries.Select(query =>
                $"{test.IdCount} IDs, {query.Name}: {(query.IsControlQuery ? test.LinqContainsShape : test.RhetosFilterShape)}"));
            var actualReport = tests.SelectMany(test =>
            {
                var ids = CreateTest10SimpleRecords(test.IdCount).Select(record => record.ID).ToList();
                return queries.Select(query =>
                    $"{test.IdCount} IDs, {query.Name}: {SummarizeIdListFilterSql(query.Create(ids).Select(item => item.ID).GetSqlQuery())}");
            });

            string expected = string.Join(Environment.NewLine, expectedReport);
            string actual = string.Join(Environment.NewLine, actualReport);
            Assert.AreEqual(expected, actual, $"{Environment.NewLine}Expected:{Environment.NewLine}{expected}{Environment.NewLine}Actual:{Environment.NewLine}{actual}");
        }

        /// <summary>
        /// Returns a short description of how the SQL query filters by an ID list, for example "IN (250 parameters)", "OPENJSON" or "#RhetosIdList".
        /// </summary>
        private static string SummarizeIdListFilterSql(string sql)
        {
            var inListParameterCounts = Regex.Matches(sql, @"\[ID\] IN \((?<parameters>@\w+(, @\w+)*)\)")
                .Select(match => $"IN ({match.Groups["parameters"].Value.Split(", ").Length} parameters)");
            var otherFeatures = new[] { "OPENJSON", nameof(Common.FilterId), IdListTable }
                .Where(feature => sql.Contains(feature, StringComparison.OrdinalIgnoreCase));
            return string.Join(", ", inListParameterCounts.Concat(otherFeatures));
        }

        [TestMethod]
        [DataRow(0, 0, "")]
        [DataRow(1, 1, "")]
        [DataRow(199, 1, "")]
        [DataRow(200, 1, "200")]
        [DataRow(2099, 1, "2099")]
        public void LoadByIdsReadsOnce(int idCount, int expectedReads, string expectedTables)
        {
            var sqlLog = new SqlExecuterLog();
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder
                .ConfigureSqlExecuterMonitor(sqlLog)
                .ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(idCount + 1); // The last record is not requested.
            ReplaceTest10SimpleRecords(scope, records);
            var requestedRecords = records.Take(idCount).ToList();

            var loaded = repository.Load(requestedRecords.Select(record => record.ID).ToList());

            CollectionAssert.AreEqual(
                requestedRecords.Select(record => record.i).ToList(),
                loaded.Select(item => item.i).OrderBy(i => i).ToList());
            Assert.AreEqual(expectedReads, entityFrameworkLog.Count, string.Join(Environment.NewLine, entityFrameworkLog));
            Assert.AreEqual(expectedTables, SummarizeIdListTables(scope, sqlLog));
        }

        /// <summary>
        /// The size of an earlier list must not be used for a later list. In consecutive scopes on the same pooled connection
        /// the SQL text of the query is the same, including the temporary table's name, so SQL Server could reuse the query plan.
        /// </summary>
        [TestMethod]
        public void SqlServerKnowsSizeOfEachIdList()
        {
            var listSizes = new[] { LargeIdListSize, 5000, LargeIdListSize };
            var listSizesInPlans = new List<double>();
            var executedQueries = new List<string>();
            var sessionIds = new List<short>();
            foreach (int listSize in listSizes)
            {
                var entityFrameworkLog = new List<string>();
                using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
                var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
                var ids = CreateTest10SimpleRecords(listSize).Select(record => record.ID).ToList();

                Assert.AreEqual(0, repository.Filter(repository.Query(), ids).Select(item => item.ID).ToList().Count);
                executedQueries.Add(entityFrameworkLog.Single());
                listSizesInPlans.Add(ReadIdListSizeFromQueryPlan(scope, executedQueries.Last()));
                sessionIds.Add(ReadSessionId(scope));
            }

            Assert.AreEqual(1, sessionIds.Distinct().Count(), $"All scopes are expected to run on the same pooled connection. Session IDs: {string.Join(", ", sessionIds)}.");
            Assert.AreEqual(1, executedQueries.Distinct().Count(), string.Join(Environment.NewLine, executedQueries));
            Assert.AreEqual(TestUtility.Dump(listSizes), TestUtility.Dump(listSizesInPlans));
        }

        /// <summary>
        /// The queries have the same SQL text, including the temporary table's name, and each one must read the list of its own scope.
        /// </summary>
        [TestMethod]
        public void SameQueryInConsecutiveScopesReadsItsOwnIdList()
        {
            var executedQueries = new List<string>();
            foreach (int recordCount in new[] { 2, 5, 3 })
            {
                var entityFrameworkLog = new List<string>();
                using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
                var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
                var requested = CreateTest10SimpleRecords(recordCount);
                ReplaceTest10SimpleRecords(scope, requested.Concat(CreateTest10SimpleRecords(10)));

                var ids = repository.Filter(repository.Query(), CreateIdList(requested, LargeIdListSize)).Select(item => item.ID).ToList();

                Assert.AreEqual(TestUtility.DumpSorted(requested.Select(record => record.ID)), TestUtility.DumpSorted(ids));
                executedQueries.Add(entityFrameworkLog.Single());
            }
            Assert.AreEqual(1, executedQueries.Distinct().Count(), string.Join(Environment.NewLine, executedQueries));
        }

        /// <summary>
        /// Each kind of EF Core command must have the option that prevents SQL Server from reusing a query plan of an earlier list.
        /// </summary>
        [TestMethod]
        [DataRow("ToList")]
        [DataRow("ToListAsync")]
        [DataRow("ExecuteUpdate")]
        [DataRow("ExecuteUpdateAsync")]
        [DataRow("ExecuteDelete")]
        [DataRow("ExecuteDeleteAsync")]
        public void LargeIdListInEachKindOfCommand(string command)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var requested = CreateTest10SimpleRecords(3);
            ReplaceTest10SimpleRecords(scope, requested.Concat(CreateTest10SimpleRecords(10)));
            var query = repository.Filter(repository.Query(), CreateIdList(requested, LargeIdListSize));

            int affectedRecords = command switch
            {
                "ToList" => query.ToList().Count,
                "ToListAsync" => query.ToListAsync().GetAwaiter().GetResult().Count,
                "ExecuteUpdate" => query.ExecuteUpdate(update => update.SetProperty(item => item.i, 100)),
                "ExecuteUpdateAsync" => query.ExecuteUpdateAsync(update => update.SetProperty(item => item.i, 100)).GetAwaiter().GetResult(),
                "ExecuteDelete" => query.ExecuteDelete(),
                "ExecuteDeleteAsync" => query.ExecuteDeleteAsync().GetAwaiter().GetResult(),
                _ => throw new ArgumentException(command),
            };

            Assert.AreEqual(requested.Count, affectedRecords);
            StringAssert.EndsWith(entityFrameworkLog.Single(), "OPTION (RECOMPILE)");
        }

        /// <summary>
        /// A query without an ID list in a temporary table must be able to reuse its query plan.
        /// </summary>
        [TestMethod]
        [DataRow("Filter", 199)] // One less than the smallest list that is inserted into a temporary table.
        [DataRow("LINQ Contains", 200)]
        [DataRow("LINQ Contains", 2099)] // EF Core sends this list as JSON.
        [DataRow("no list", 0)]
        public void OtherQueriesReuseQueryPlan(string filter, int idCount)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(3);
            ReplaceTest10SimpleRecords(scope, records);
            var ids = CreateIdList(records, idCount);

            var query = filter switch
            {
                "Filter" => repository.Filter(repository.Query(), ids),
                "LINQ Contains" => repository.Query().Where(item => ids.Contains(item.ID)),
                "no list" => repository.Query(),
                _ => throw new ArgumentException(filter),
            };

            Assert.AreEqual(records.Count, query.ToList().Count);
            string sql = entityFrameworkLog.Single();
            Assert.IsFalse(sql.Contains("RECOMPILE", StringComparison.OrdinalIgnoreCase), sql);
        }

        /// <summary>
        /// Executes the query, and returns the row count of the ID list's temporary table that SQL Server used when it created the query plan.
        /// </summary>
        /// <remarks>
        /// It reads the table's cardinality instead of the operator's estimated rows, because a plan that looks up
        /// each ID in the list estimates one row for each look-up, for a list of any size.
        /// </remarks>
        private static double ReadIdListSizeFromQueryPlan(IUnitOfWorkScope scope, string sql)
        {
            var sqlExecuter = scope.Resolve<ISqlExecuter>();
            var transaction = scope.Resolve<IPersistenceTransaction>();
            var plans = new List<string>();

            // The option is set in a separate command, because SQL Server reuses a query plan only for the same command text.
            sqlExecuter.ExecuteSql("SET STATISTICS XML ON;");
            using (var command = transaction.Connection.CreateCommand())
            {
                command.Transaction = transaction.Transaction;
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                do
                {
                    bool isPlan = reader.GetName(0).Contains("XML Showplan", StringComparison.Ordinal);
                    while (reader.Read())
                        if (isPlan)
                            plans.Add((string)reader.GetValue(0));
                } while (reader.NextResult());
            }
            sqlExecuter.ExecuteSql("SET STATISTICS XML OFF;");

            return XDocument.Parse(plans.Single())
                .Descendants()
                .Where(element => element.Name.LocalName == "RelOp" && element.Elements().Elements().Any(IsIdListTable))
                .Select(operation => (double)operation.Attribute("TableCardinality"))
                .Distinct()
                .Single();
        }

        private static bool IsIdListTable(XElement element) =>
            element.Name.LocalName == "Object"
            && element.Attribute("Table")?.Value.StartsWith("[" + IdListTable, StringComparison.Ordinal) == true;

        [TestMethod]
        public void IdListTableOutlivesItsCreateCommand()
        {
            var sqlLog = new SqlExecuterLog();
            using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var ids = CreateTest10SimpleRecords(LargeIdListSize).Select(record => record.ID).ToList();

            Assert.AreEqual(0, repository.Filter(repository.Query(), ids).Count());
            Assert.AreEqual(0, repository.Filter(repository.Query(), ids).Count());

            Assert.AreEqual($"{ids.Count}, {ids.Count}", SummarizeIdListTables(scope, sqlLog));
        }

        [TestMethod]
        public void IdListTableInConsecutiveScopes()
        {
            var ids = CreateTest10SimpleRecords(LargeIdListSize).Select(record => record.ID).ToList();

            // The first scope is committed, so its connection returns to the pool with the temporary table, and the next scope reuses it.
            // The next scope creates a table with the same name, so it would fail if the first one was not removed.
            var sessionIds = new List<short>();
            foreach (bool commit in new[] { true, false })
            {
                var sqlLog = new SqlExecuterLog();
                using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
                var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
                Assert.AreEqual(0, repository.Filter(repository.Query(), ids).Count());
                Assert.AreEqual($"{ids.Count}", SummarizeIdListTables(scope, sqlLog));
                sessionIds.Add(ReadSessionId(scope));
                if (commit)
                    scope.CommitAndClose();
            }
            Assert.AreEqual(1, sessionIds.Distinct().Count(), $"Both scopes are expected to run on the same pooled connection. Session IDs: {string.Join(", ", sessionIds)}.");
        }

        [TestMethod]
        public void LargeIdListNotInResults()
        {
            using var scope = TestScope.Create();
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(4);
            ReplaceTest10SimpleRecords(scope, records);
            var randomIds = CreateTest10SimpleRecords(LargeIdListSize).Select(record => record.ID).ToList();

            // An earlier list in the same scope contains the records that are expected outside the tested list.
            var earlierIds = records.Skip(2).Select(record => record.ID).Concat(randomIds).ToList();
            Assert.AreEqual("2, 3", TestUtility.DumpSorted(repository.Query(new FilterCriteria("ID", "In", earlierIds)).Select(item => item.i).ToList()));

            var ids = records.Take(2).Select(record => record.ID).Concat(randomIds).ToList();
            Assert.AreEqual("2, 3", TestUtility.DumpSorted(repository.Query(new FilterCriteria("ID", "NotIn", ids)).Select(item => item.i).ToList()));
        }

        [TestMethod]
        [DataRow("In", true, true)]
        [DataRow("In", false, true)]
        [DataRow("NotIn", true, true)]
        [DataRow("NotIn", false, true)]
        [DataRow("In", true, false)]
        [DataRow("In", false, false)]
        [DataRow("NotIn", true, false)]
        [DataRow("NotIn", false, false)]
        public void LargeNullableIdListResults(string operation, bool listContainsNull, bool useDatabaseNullSemantics)
        {
            var sqlLog = new SqlExecuterLog();
            using var scope = TestScope.Create(builder => builder
                .ConfigureUseDatabaseNullSemantics(useDatabaseNullSemantics)
                .ConfigureSqlExecuterMonitor(sqlLog));
            var repository = scope.Resolve<Common.DomRepository>().TestReference;
            scope.Resolve<ISqlExecuter>().ExecuteSql("DELETE FROM TestReference.Child; DELETE FROM TestReference.Parent;");

            var parents = Enumerable.Range(0, 3).Select(index => new TestReference.Parent { ID = Guid.NewGuid(), Name = "p" + index }).ToList();
            repository.Parent.Insert(parents);
            var children = parents.Select(parent => (Guid?)parent.ID).Append(null)
                .Select((parentId, index) => new TestReference.Child { ID = Guid.NewGuid(), ParentID = parentId, Name = "c" + index })
                .ToList();
            repository.Child.Insert(children);

            // The list contains the first parent twice, the second parent once, and does not contain the third parent.
            var parentIds = new Guid?[] { parents[0].ID, parents[1].ID, parents[0].ID }
                .Concat(Enumerable.Range(0, LargeIdListSize).Select(_ => (Guid?)Guid.NewGuid()))
                .Concat(listContainsNull ? [null] : [])
                .ToList();
            bool isIn = operation == "In";

            var expected = children
                .Where(child => (useDatabaseNullSemantics ? EvaluateSqlIn(child.ParentID, parentIds) : parentIds.Contains(child.ParentID)) == isIn)
                .Select(child => child.Name);
            var actual = repository.Child.Query(new FilterCriteria(nameof(TestReference.Child.ParentID), operation, parentIds)).Select(child => child.Name).ToList();
            Assert.AreEqual(TestUtility.DumpSorted(expected), TestUtility.DumpSorted(actual));
            Assert.AreEqual($"{parentIds.Distinct().Count()}", SummarizeIdListTables(scope, sqlLog));
        }

        /// <summary>
        /// Returns the result of the SQL 'IN' operation with the three-valued logic: unknown (null) for a null value,
        /// and unknown for a value that is not in a list that contains null.
        /// </summary>
        private static bool? EvaluateSqlIn(Guid? value, List<Guid?> list) =>
            value == null ? null
            : list.Contains(value) ? true
            : list.Contains(null) ? null
            : false;

        private static short ReadSessionId(IUnitOfWorkScope scope) => (short)ReadValue(scope, "SELECT @@SPID");

        /// <summary>
        /// Returns the row count of each temporary table with an ID list from the SQL log, in the order of creation, for example "200, 300".
        /// </summary>
        private static string SummarizeIdListTables(IUnitOfWorkScope scope, SqlExecuterLog sqlLog) =>
            string.Join(", ", FindIdListTables(sqlLog)
                .Select(table => ReadValue(scope, $"SELECT COUNT(*) FROM {table}")));

        private static object ReadValue(IUnitOfWorkScope scope, string sql)
        {
            object value = null;
            scope.Resolve<ISqlExecuter>().ExecuteReader(sql, reader => value = reader.GetValue(0));
            return value;
        }

        /// <summary>
        /// Returns the names of the temporary tables where EF Core on SQL Server inserted the large ID lists, in the order of creation.
        /// </summary>
        internal static List<string> FindIdListTables(SqlExecuterLog sqlLog) =>
            sqlLog.Select(sql => Regex.Match(sql, $@"CREATE TABLE (?<table>{IdListTable}\w*)"))
                .Where(match => match.Success)
                .Select(match => match.Groups["table"].Value)
                .ToList();
#endif
    }
}
