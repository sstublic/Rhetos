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
    /// EF Core does not use the table: on SQL Server it sends a large ID list as a table-valued parameter,
    /// on PostgreSQL as an array parameter.
    /// </summary>
    [TestClass]
    public class FilterByIdsTest
    {
        /// <summary>
        /// The smallest ID list that EF6 filters by the Common.FilterId table,
        /// and that EF Core on SQL Server sends as a table-valued parameter.
        /// </summary>
        internal const int LargeIdListSize = 200;

#if RHETOS_MSSQL
        /// <summary>
        /// The table-valued parameter where EF Core on SQL Server sends a large ID list. The name of each next one in the same command ends with a number.
        /// </summary>
        private const string IdListParameter = "@RhetosIdList";

        private const string RecompileOption = "OPTION (RECOMPILE)";
#endif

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
                    scope.Resolve<Common.DomRepository>().TestAuditable.Simple2.Update(items);
                },
                verify: scope => Assert.AreEqual(ids.Count, scope.Resolve<Common.DomRepository>().TestAuditable.Simple2.Load(ids).Count(item => item.Name.EndsWith('x'))));
        }

        [TestMethod]
        public void LargeIdList_InvalidData()
        {
            var items = Enumerable.Range(0, LargeIdListSize)
                .Select(index => new TestInvalidData.Simple2 { ID = Guid.NewGuid(), Name = "x" + index })
                .ToList();
            var ids = items.Select(item => item.ID).ToList();
            AssertIdListTableUsedByProvider(
                act: scope => scope.Resolve<Common.DomRepository>().TestInvalidData.Simple2.Insert(items),
                verify: scope => Assert.AreEqual(ids.Count, scope.Resolve<Common.DomRepository>().TestInvalidData.Simple2.Load(ids).Length));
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
                    "Contains C (xc", ", 5)"),
                commandWithIds: "LEN([s].[Name])");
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
                },
                commandWithIds: "LIKE N'%lock%'");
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
                },
                commandWithIds: "LIKE N'LockExceptName%'");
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
                },
                commandWithIds: "[Count] < 0");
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
                },
                verify: scope => Assert.AreEqual(ids.Count, scope.Resolve<Common.DomRepository>().TestRowPermissions.SimpleRP.Load(ids).Count(item => item.value == 1001)));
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
                    "Updating a record that does not exist in database."),
                commandWithIds: "SELECT [s].[ID]");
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
                    scope.Resolve<Common.DomRepository>().TestChangesOnReferenced.Tested.Update(items);
                },
                verify: scope =>
                {
                    var computed = scope.Resolve<Common.DomRepository>().TestChangesOnReferenced.TestedInfo.Load(ids);
                    Assert.AreEqual(ids.Count, computed.Length);
                    Assert.AreEqual("tx-p-s", TestUtility.DumpSorted(computed.Select(item => item.Info).Distinct()));
                },
                commandWithIds: "FROM [TestChangesOnReferenced].[ComputeTestedInfo]");
        }

        /// <summary>
        /// Executes <paramref name="arrange"/>, <paramref name="act"/> and <paramref name="verify"/> in one transaction, and asserts that
        /// <paramref name="act"/> used the Common.FilterId table on EF6, but not on EF Core,
        /// and that on EF Core with SQL Server it read the IDs from a table-valued parameter, with a new query plan,
        /// unless the IDs filter an in-memory query (<paramref name="inMemoryQuery"/>).
        /// If <paramref name="act"/> also reads the same IDs in other commands, <paramref name="commandWithIds"/> is a part of the SQL
        /// that selects the tested command on EF Core with SQL Server.
        /// A check of the results that also filters by IDs must be in <paramref name="verify"/>, because it reads the IDs in the same way.
        /// The Common.FilterId usage is detected by the SQL commands executed by Rhetos and by the table's row count,
        /// since the inserted IDs are deleted only when the transaction is committed.
        /// </summary>
        private static void AssertIdListTableUsedByProvider(
            Action<IUnitOfWorkScope> act,
            Action<IUnitOfWorkScope> arrange = null,
            Action<IUnitOfWorkScope> verify = null,
            string commandWithIds = "",
            bool inMemoryQuery = false)
        {
            string filterIdTable = typeof(Common.FilterId).FullName;
            var sqlLog = new SqlExecuterLog();
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder =>
            {
                builder.ConfigureSqlExecuterMonitor(sqlLog);
#if RHETOS_MSSQL
                builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog);
#endif
            });
            var filterIdRepository = scope.Resolve<Common.DomRepository>().Common.FilterId;

            arrange?.Invoke(scope);
            int rowCountBefore = filterIdRepository.Query().Count();
            sqlLog.Clear();
            entityFrameworkLog.Clear();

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
            int commandsWithIdList = entityFrameworkLog.Count(sql =>
                sql.Contains(commandWithIds, StringComparison.Ordinal)
                && FindIdLists(sql).Count > 0
                && sql.EndsWith(RecompileOption, StringComparison.Ordinal));
            Console.WriteLine($"{IdListParameter} commands: {commandsWithIdList}");
            if (inMemoryQuery)
                Assert.AreEqual(0, commandsWithIdList, $"An in-memory query is expected to filter by the ID list without the parameter {IdListParameter}.");
            else
                Assert.IsTrue(commandsWithIdList > 0, $"EF Core on SQL Server is expected to read large ID lists from the parameter {IdListParameter}, with {RecompileOption}.");
#endif

            verify?.Invoke(scope);
        }

        private static void ExecuteSaveCommand(IUnitOfWorkScope scope, SaveEntityCommandInfo saveInfo)
        {
            var commands = scope.Resolve<IPluginsContainer<ICommandImplementation>>();
            commands.GetImplementations(saveInfo.GetType()).Single().Execute(saveInfo);
        }

        //=======================================================================
        // Results for different list sizes, including the limits of the ID list translation on EF Core with SQL Server:
        // The ID filters (Filter, Query(ids), and Load(ids)) and the generic In filter on ID and reference properties
        // send a list of 200 or more IDs as one table-valued parameter, and filter by a subquery on that parameter.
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
#if RHETOS_EF6
            var expected = records.Append(records[0]); // EF6 loads the record twice, because the two IDs are in different batches.
#else
            var expected = records;
#endif

            CollectionAssert.AreEqual(
                expected.Select(record => record.i).OrderBy(i => i).ToList(),
                repository.Load(ids).Select(item => item.i).OrderBy(i => i).ToList());
        }

#if RHETOS_EF6
        [TestMethod]
        public void LoadByIdsInBatches()
        {
            var sqlLog = new SqlExecuterLog();
            using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(1101); // The last record is not requested.
            ReplaceTest10SimpleRecords(scope, records);
            var requestedRecords = records.Take(1100).ToList();
            sqlLog.Clear();
            var entityFrameworkLog = new List<string>();
            scope.Resolve<Common.EntityFrameworkContext>().Database.Log = entityFrameworkLog.Add;

            var loaded = repository.Load(requestedRecords.Select(record => record.ID).ToList());

            CollectionAssert.AreEqual(
                requestedRecords.Select(record => record.i).ToList(),
                loaded.Select(item => item.i).OrderBy(i => i).ToList());
            Assert.AreEqual(3, entityFrameworkLog.Count(text => text.Contains("[Test10].[Simple]", StringComparison.Ordinal)), "Batches of 500 IDs.");
            Assert.AreEqual("", string.Join(Environment.NewLine, sqlLog), "The IDs are not inserted into the Common.FilterId table.");
        }
#endif

        /// <summary>
        /// The IDs must not be read from the database, because an in-memory query would read them again for each record.
        /// </summary>
        [TestMethod]
        public void LoadByIdsOnDataInMemory()
        {
            var sqlLog = new SqlExecuterLog();
            var entityFrameworkLog = new List<string>();
#if RHETOS_EF6
            using var scope = TestScope.Create(builder => builder.ConfigureSqlExecuterMonitor(sqlLog));
            scope.Resolve<Common.EntityFrameworkContext>().Database.Log = entityFrameworkLog.Add;
#else
            using var scope = TestScope.Create(builder => builder
                .ConfigureSqlExecuterMonitor(sqlLog)
                .ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
#endif
            var items = Enumerable.Range(0, LargeIdListSize + 1)
                .Select(index => new Common.Queryable.Test10_Simple { ID = Guid.NewGuid(), i = index })
                .ToList();
            var ids = items.Take(LargeIdListSize).Select(item => item.ID).ToList();
            var repository = new InMemoryRepository(scope, items);

            CollectionAssert.AreEqual(ids, repository.Load(ids).Select(item => item.ID).ToList());
            Assert.AreEqual("", string.Join(Environment.NewLine, sqlLog.Concat(entityFrameworkLog)));
        }

        private sealed class InMemoryRepository : Common.QueryableRepositoryBase<Common.Queryable.Test10_Simple, Test10.Simple>
        {
            private readonly List<Common.Queryable.Test10_Simple> _items;

            public InMemoryRepository(IUnitOfWorkScope scope, List<Common.Queryable.Test10_Simple> items)
            {
                _domRepository = scope.Resolve<Common.DomRepository>();
                _executionContext = scope.Resolve<Common.ExecutionContext>();
                _items = items;
            }

            public override IQueryable<Common.Queryable.Test10_Simple> Query() => _items.AsQueryable();
        }

        [TestMethod]
        public void TwoLargeIdListsInOneQuery()
        {
            var entityFrameworkLog = new List<string>();
#if RHETOS_MSSQL
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
#else
            using var scope = TestScope.Create();
#endif
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(4);
            ReplaceTest10SimpleRecords(scope, records);

            // One list is required and the other one is excluded, so the result would be different if the lists were swapped, or if one list was used twice.
            var requiredIds = CreateIdList(records.Take(2), LargeIdListSize);
            var excludedIds = CreateIdList(records.Skip(1).Take(2), LargeIdListSize + 100);
            var query = repository.Filter(repository.Query(new FilterCriteria("ID", "NotIn", excludedIds)), requiredIds);

            Assert.AreEqual("0", TestUtility.DumpSorted(query.Select(item => item.i).ToList()));
#if RHETOS_MSSQL
            string sql = entityFrameworkLog.Single();
            Assert.AreEqual($"{IdListParameter}, {IdListParameter}0", string.Join(", ", FindIdLists(sql)), sql);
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
        /// The filters read the IDs by the DbContext of the unit of work, so they must use the ORM utility of the same unit of work.
        /// </summary>
        [TestMethod]
        public void ExecutionContextOrmUtilityIsOfTheSameScope()
        {
            using var scope = TestScope.Create();
            Assert.AreSame(scope.Resolve<IOrmUtility>(), scope.Resolve<Common.ExecutionContext>().OrmUtility);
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
                (200, "IN (200 parameters)", IdListParameter), // The smallest list that the Rhetos filters send as a table-valued parameter.
                (2099, "OPENJSON", IdListParameter), // Above EF Core's limit of 2098 parameters.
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
        /// Returns a short description of how the SQL query filters by an ID list, for example "IN (250 parameters)", "OPENJSON" or "@RhetosIdList".
        /// </summary>
        private static string SummarizeIdListFilterSql(string sql)
        {
            var inListParameterCounts = Regex.Matches(sql, @"\[ID\] IN \((?<parameters>@\w+(, @\w+)*)\)")
                .Select(match => $"IN ({match.Groups["parameters"].Value.Split(", ").Length} parameters)");
            var otherFeatures = new[] { "OPENJSON", nameof(Common.FilterId), IdListParameter }
                .Where(feature => sql.Contains(feature, StringComparison.OrdinalIgnoreCase));
            return string.Join(", ", inListParameterCounts.Concat(otherFeatures));
        }

        [TestMethod]
        [DataRow(0, 0, 0)]
        [DataRow(1, 1, 0)]
        [DataRow(199, 1, 0)]
        [DataRow(200, 1, 1)]
        [DataRow(2099, 1, 1)]
        public void LoadByIdsReadsOnce(int idCount, int expectedReads, int expectedIdLists)
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().Test10.Simple;
            var records = CreateTest10SimpleRecords(idCount + 1); // The last record is not requested.
            ReplaceTest10SimpleRecords(scope, records);
            var requestedRecords = records.Take(idCount).ToList();

            var loaded = repository.Load(requestedRecords.Select(record => record.ID).ToList());

            CollectionAssert.AreEqual(
                requestedRecords.Select(record => record.i).ToList(),
                loaded.Select(item => item.i).OrderBy(i => i).ToList());
            Assert.AreEqual(expectedReads, entityFrameworkLog.Count, string.Join(Environment.NewLine, entityFrameworkLog));
            Assert.AreEqual(expectedIdLists, entityFrameworkLog.Sum(sql => FindIdLists(sql).Count));
        }

        /// <summary>
        /// The size of an earlier list must not be used for a later list. In consecutive scopes on the same pooled connection
        /// the SQL text of the query is the same, so SQL Server could reuse the query plan.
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

                var query = repository.Filter(repository.Query(), ids).Select(item => item.ID);

                Assert.AreEqual(0, query.ToList().Count);
                executedQueries.Add(entityFrameworkLog.Single());
                listSizesInPlans.Add(ReadIdListSizeFromQueryPlan(scope, query, executedQueries.Last()));
                sessionIds.Add(ReadSessionId(scope));
            }

            Assert.AreEqual(1, sessionIds.Distinct().Count(), $"All scopes are expected to run on the same pooled connection. Session IDs: {string.Join(", ", sessionIds)}.");
            Assert.AreEqual(1, executedQueries.Distinct().Count(), string.Join(Environment.NewLine, executedQueries));
            Assert.AreEqual(TestUtility.Dump(listSizes), TestUtility.Dump(listSizesInPlans));
        }

        /// <summary>
        /// The queries return the same records without the index, but SQL Server could not look up each ID in the list.
        /// </summary>
        [TestMethod]
        public void IdListTypeHasUniqueClusteredIndex()
        {
            using var scope = TestScope.Create();
            var indexes = new List<string>();
            scope.Resolve<ISqlExecuter>().ExecuteReader(
                @"SELECT i.type_desc, i.is_unique, COL_NAME(ic.object_id, ic.column_id)
                FROM sys.table_types t
                INNER JOIN sys.indexes i ON i.object_id = t.type_table_object_id
                LEFT JOIN sys.index_columns ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
                WHERE t.user_type_id = TYPE_ID('Common.IdList')",
                reader => indexes.Add($"{reader.GetString(0)}, unique: {reader.GetBoolean(1)}, column: {(reader.IsDBNull(2) ? "" : reader.GetString(2))}"));

            Assert.AreEqual("CLUSTERED, unique: True, column: Value", string.Join("; ", indexes));
        }

        /// <summary>
        /// Each kind of EF Core command must have the option that prevents SQL Server from reusing a query plan of an earlier list.
        /// </summary>
        [TestMethod]
        [DataRow("ToList", 3)]
        [DataRow("ToListAsync", 3)]
        [DataRow("Count", 3)]
        [DataRow("paging", 2)]
        [DataRow("ExecuteUpdate", 3)]
        [DataRow("ExecuteUpdateAsync", 3)]
        [DataRow("ExecuteDelete", 3)]
        [DataRow("ExecuteDeleteAsync", 3)]
        public void LargeIdListInEachKindOfCommand(string command, int expectedRecords)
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
                "Count" => query.Count(),
                "paging" => query.OrderBy(item => item.i).Skip(1).Take(5).ToList().Count,
                "ExecuteUpdate" => query.ExecuteUpdate(update => update.SetProperty(item => item.i, 100)),
                "ExecuteUpdateAsync" => query.ExecuteUpdateAsync(update => update.SetProperty(item => item.i, 100)).GetAwaiter().GetResult(),
                "ExecuteDelete" => query.ExecuteDelete(),
                "ExecuteDeleteAsync" => query.ExecuteDeleteAsync().GetAwaiter().GetResult(),
                _ => throw new ArgumentException(command),
            };

            Assert.AreEqual(expectedRecords, affectedRecords);
            StringAssert.EndsWith(entityFrameworkLog.Single(), RecompileOption);
        }

        /// <summary>
        /// A split query sends one command for the records and one for their linked items. Each command reads the same list again.
        /// </summary>
        [TestMethod]
        public void LargeIdListInSplitQuery()
        {
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder.ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
            var repository = scope.Resolve<Common.DomRepository>().TestLazyLoad;
            var parents = Enumerable.Range(0, 3).Select(index => new TestLazyLoad.Parent { ID = Guid.NewGuid(), Name = "p" + index }).ToList();
            repository.Parent.Insert(parents);
            var bases = parents.Select(parent => new TestLazyLoad.SimpleBase { ID = Guid.NewGuid(), Name = "b-" + parent.Name }).ToList();
            repository.SimpleBase.Insert(bases);
            repository.Simple.Insert(parents.Zip(bases, (parent, simpleBase) =>
                new TestLazyLoad.Simple { ID = simpleBase.ID, ParentID = parent.ID, Name = "c-" + parent.Name }).ToList());
            var ids = parents.Take(2) // The last parent is not requested.
                .Select(parent => parent.ID)
                .Concat(CreateTest10SimpleRecords(LargeIdListSize).Select(record => record.ID))
                .ToList();
            entityFrameworkLog.Clear();

            var loaded = repository.Parent.Filter(repository.Parent.Query(), ids).Include(parent => parent.Children).AsSplitQuery().ToList();

            Assert.AreEqual("p0: c-p0, p1: c-p1", TestUtility.DumpSorted(loaded, parent => $"{parent.Name}: {string.Join("/", parent.Children.Select(child => child.Name))}"));
            Assert.AreEqual($"{IdListParameter}; {IdListParameter}", string.Join("; ", entityFrameworkLog.Select(sql => string.Join(", ", FindIdLists(sql)))));
            foreach (string sql in entityFrameworkLog)
                StringAssert.EndsWith(sql, RecompileOption);
        }

        /// <summary>
        /// A query without an ID list in a table-valued parameter must be able to reuse its query plan.
        /// </summary>
        [TestMethod]
        [DataRow("Filter", 199)] // One less than the smallest list that is sent as a table-valued parameter.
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
        /// Executes the query with the given SQL text (see <see cref="TestScopeContainerBuilderExtensions.ConfigureEntityFrameworkCommandMonitor"/>),
        /// and returns the row count of the ID list that SQL Server used when it created the query plan.
        /// </summary>
        /// <remarks>
        /// It reads the cardinality of the table-valued parameter instead of the operator's estimated rows, because a plan that looks up
        /// each ID in the list estimates one row for each look-up, for a list of any size.
        /// </remarks>
        private static double ReadIdListSizeFromQueryPlan(IUnitOfWorkScope scope, IQueryable query, string sql)
        {
            var sqlExecuter = scope.Resolve<ISqlExecuter>();
            var transaction = scope.Resolve<IPersistenceTransaction>();
            var plans = new List<XDocument>();

            // The option is set in a separate command, because SQL Server reuses a query plan only for the same command text.
            sqlExecuter.ExecuteSql("SET STATISTICS XML ON;");
            using (var command = query.CreateDbCommand()) // It contains the parameter with the IDs, but not the option that is added when EF Core executes the query.
            {
                command.Transaction = transaction.Transaction;
                command.CommandText = sql;
                using var reader = command.ExecuteReader();
                do
                {
                    bool isPlan = reader.GetName(0).Contains("XML Showplan", StringComparison.Ordinal);
                    while (reader.Read())
                        if (isPlan)
                            plans.Add(XDocument.Parse((string)reader.GetValue(0)));
                } while (reader.NextResult());
            }
            sqlExecuter.ExecuteSql("SET STATISTICS XML OFF;");

            return plans.Single()
                .Descendants()
                .Where(element => element.Name.LocalName == "RelOp" && element.Elements().Elements().Any(IsIdList))
                .Select(operation => (double)operation.Attribute("TableCardinality"))
                .Distinct()
                .Single();
        }

        private static bool IsIdList(XElement element) =>
            element.Name.LocalName == "Object"
            && element.Attribute("Table")?.Value == $"[{IdListParameter}]";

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
            var entityFrameworkLog = new List<string>();
            using var scope = TestScope.Create(builder => builder
                .ConfigureUseDatabaseNullSemantics(useDatabaseNullSemantics)
                .ConfigureEntityFrameworkCommandMonitor(entityFrameworkLog));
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
            Assert.AreEqual(1, entityFrameworkLog.Sum(sql => FindIdLists(sql).Count));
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

        private static short ReadSessionId(IUnitOfWorkScope scope)
        {
            short sessionId = 0;
            scope.Resolve<ISqlExecuter>().ExecuteReader("SELECT @@SPID", reader => sessionId = reader.GetInt16(0));
            return sessionId;
        }

        /// <summary>
        /// Returns the names of the table-valued parameters where the SQL command reads the large ID lists.
        /// </summary>
        internal static List<string> FindIdLists(string sql) =>
            Regex.Matches(sql, $@"FROM (?<list>{IdListParameter}\d*)")
                .Select(match => match.Groups["list"].Value)
                .ToList();
#endif
    }
}
