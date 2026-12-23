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

using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos.CommonConcepts.Test.Mocks;
using Rhetos.CommonConcepts.Test.Tools;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.Utilities;
using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Rhetos.CommonConcepts.Test
{
    /// <summary>
    /// SQL Server implementation of <see cref="IOrmUtility.WhereContains"/> and <see cref="IOrmUtility.OptimizeContains(IQueryable, Expression)"/>,
    /// with the temporary tables of <see cref="MsSqlIdListTable"/>. The queries are translated to SQL without connecting to the database,
    /// and the SQL commands of the tables are recorded instead of executed.
    /// </summary>
    [TestClass]
    public class MsSqlContainsOptimizationTest
    {
        [TestMethod]
        public void WhereContainsSmallList()
        {
            var test = new IdListFixture();
            var ids = CreateIds(199);

            string sql = test.OrmUtility.WhereContains(test.DbContext.Items, ids, item => item.ID).ToQueryString();

            Assert.AreEqual("IN, parameters: 200", SummarizeListTranslation(sql), sql);
            Assert.AreEqual("", test.SqlExecuter.Report());
        }

        [TestMethod]
        public void WhereContainsLargeList()
        {
            var test = new IdListFixture();
            var ids = CreateIds(200);

            string sql = test.OrmUtility.WhereContains(test.DbContext.Items, ids, item => item.ID).ToQueryString();

            Assert.AreEqual("#RhetosIdList, parameters: 0", SummarizeListTranslation(sql), sql);
            Assert.AreEqual("CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1", test.SqlExecuter.Report());
            Assert.AreEqual("@ids NVarChar size -1", test.SqlExecuter.ReportInsertParameterTypes()); // Size -1 is nvarchar(max), for a list of any size.
            CollectionAssert.AreEqual(test.SqlExecuter.CreatedTables(), test.SqlExecuter.InsertedTables());
            CollectionAssert.AreEqual(test.SqlExecuter.InsertedTables(), ReadIdListTables(sql), sql);
            CollectionAssert.AreEqual(ids.Select(id => (Guid?)id).ToList(), test.SqlExecuter.InsertedIds().Single());
        }

        [TestMethod]
        public void LargeListsInTwoQueries()
        {
            var test = new IdListFixture();

            string sql1 = test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(200), item => item.ID).ToQueryString();
            string sql2 = test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(300), item => item.ID).ToQueryString();

            Assert.AreEqual(
                "CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1; CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1",
                test.SqlExecuter.Report());
            var tables = test.SqlExecuter.InsertedTables();
            Assert.AreEqual(2, tables.Distinct().Count());
            CollectionAssert.AreEqual(test.SqlExecuter.CreatedTables(), tables);
            CollectionAssert.AreEqual(tables, ReadIdListTables(sql1).Concat(ReadIdListTables(sql2)).ToList());
            Assert.AreEqual(ReplaceGeneratedTableNames(sql1), ReplaceGeneratedTableNames(sql2), "The same SQL text for any list, except the table name.");
        }

        [TestMethod]
        public void LargeListsInOnePredicate()
        {
            var test = new IdListFixture();
            var predicate = test.CreateGenericFilterPredicate(
                new PropertyFilter { Property = nameof(Item.ID), Operation = "In", Value = CreateIds(200) },
                new PropertyFilter { Property = nameof(Item.ParentID), Operation = "In", Value = CreateIds(200) });

            string sql = test.DbContext.Items.Where((Expression<Func<Item, bool>>)test.OrmUtility.OptimizeContains(test.DbContext.Items, predicate)).ToQueryString();

            Assert.AreEqual("#RhetosIdList, parameters: 0", SummarizeListTranslation(sql), sql);
            Assert.AreEqual(
                "CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1; CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1",
                test.SqlExecuter.Report());
            Assert.AreEqual(2, test.SqlExecuter.InsertedTables().Distinct().Count());
            CollectionAssert.AreEqual(test.SqlExecuter.InsertedTables(), ReadIdListTables(sql), sql);
        }

        [TestMethod]
        [DataRow("In", true, "WHERE [i].[ParentID] IN ( SELECT [s].[Value] FROM ( SELECT Value FROM #RhetosIdList ) AS [s] )")]
        [DataRow("NotIn", true, "WHERE [i].[ParentID] NOT IN ( SELECT [s].[Value] FROM ( SELECT Value FROM #RhetosIdList ) AS [s] )")]
        // With EF Core's null semantics (not the database null semantics), a nullable ID is compared in EXISTS.
        [DataRow("In", false, "WHERE EXISTS ( SELECT 1 FROM ( SELECT Value FROM #RhetosIdList ) AS [s] WHERE [s].[Value] = [i].[ParentID] OR ([s].[Value] IS NULL AND [i].[ParentID] IS NULL))")]
        [DataRow("NotIn", false, "WHERE NOT EXISTS ( SELECT 1 FROM ( SELECT Value FROM #RhetosIdList ) AS [s] WHERE [s].[Value] = [i].[ParentID] OR ([s].[Value] IS NULL AND [i].[ParentID] IS NULL))")]
        public void GenericInFilterWithDuplicates(string operation, bool useRelationalNulls, string expectedWhere)
        {
            var test = new IdListFixture(useRelationalNulls);
            var distinctIds = CreateIds(200).Select(id => (Guid?)id).ToList();
            var idsWithDuplicates = distinctIds.Concat(distinctIds.Take(10)).ToList();

            string sql = test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.ParentID), operation, idsWithDuplicates)).ToQueryString();

            Assert.AreEqual(expectedWhere, ReadWhereClause(sql), sql);
            Assert.AreEqual("CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1", test.SqlExecuter.Report());
            CollectionAssert.AreEqual(distinctIds, test.SqlExecuter.InsertedIds().Single());
        }

        [TestMethod]
        [DataRow("In", true)]
        [DataRow("NotIn", true)]
        [DataRow("In", false)]
        [DataRow("NotIn", false)]
        public void GenericInFilterWithNull(string operation, bool useRelationalNulls)
        {
            var test = new IdListFixture(useRelationalNulls);
            var idsWithNull = CreateIds(200).Select(id => (Guid?)id).Append(null).ToList();

            string sql = test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.ParentID), operation, idsWithNull)).ToQueryString();

            Assert.AreEqual("#RhetosIdList, parameters: 0", SummarizeListTranslation(sql), sql);
            Assert.AreEqual("CREATE TABLE, parameters: 0; INSERT INTO, parameters: 1", test.SqlExecuter.Report());
            CollectionAssert.AreEqual(idsWithNull, test.SqlExecuter.InsertedIds().Single());
        }

        [TestMethod]
        public void InMemoryQuery()
        {
            var test = new IdListFixture();
            var items = CreateIds(201).Select(id => new Item { ID = id }).ToList();
            var requestedItems = items.Take(200).ToList();

            var filtered = test.OrmUtility.WhereContains(items.AsQueryable(), requestedItems.Select(item => item.ID).ToList(), item => item.ID);

            CollectionAssert.AreEqual(requestedItems, filtered.ToList());
            Assert.AreEqual("", test.SqlExecuter.Report());
        }

        [TestMethod]
        public void StringList()
        {
            var test = new IdListFixture();
            var names = Enumerable.Range(0, 300).Select(index => "name" + index).ToList();

            string sql = test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.Name), "In", names)).ToQueryString();

            Assert.AreEqual("IN, parameters: 300", SummarizeListTranslation(sql), sql);
            Assert.AreEqual("", test.SqlExecuter.Report());
        }

        public class Item : IEntity
        {
            public Guid ID { get; set; }
            public Guid? ParentID { get; set; }
            public string Name { get; set; }
        }

        private static List<Guid> CreateIds(int count) =>
            Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        /// <summary>
        /// The tested <see cref="MsSqlOrmUtility"/> with its <see cref="MsSqlIdListTable"/>, on an offline DbContext and a recording SQL executer.
        /// </summary>
        private sealed class IdListFixture
        {
            public RecordingSqlExecuter SqlExecuter { get; } = new();
            public SqlServerDbContext DbContext { get; }
            public IOrmUtility OrmUtility { get; }

            public IdListFixture(bool useRelationalNulls = true)
            {
                DbContext = new SqlServerDbContext(useRelationalNulls);
                OrmUtility = new MsSqlOrmUtility(new Lazy<MsSqlIdListTable>(() => new MsSqlIdListTable(SqlExecuter, DbContext)));
            }

            public Expression<Func<Item, bool>> CreateGenericFilterPredicate(params PropertyFilter[] filters) =>
                Factory.CreateGenericFilterHelper(new DataStructureReadParametersStub(), OrmUtility).ToExpression<Item>(filters);

            public Expression<Func<Item, bool>> CreateOptimizedGenericFilterPredicate(string property, string operation, object values) =>
                (Expression<Func<Item, bool>>)OrmUtility.OptimizeContains(
                    DbContext.Items,
                    CreateGenericFilterPredicate(new PropertyFilter { Property = property, Operation = operation, Value = values }));
        }

        /// <summary>
        /// Translates queries to SQL without connecting to the database.
        /// </summary>
        private sealed class SqlServerDbContext(bool useRelationalNulls) : DbContext
        {
            public DbSet<Item> Items => Set<Item>();

            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
                optionsBuilder.UseSqlServer("Server=NotConnected", sqlServer => sqlServer.UseRelationalNulls(useRelationalNulls));
        }

        /// <summary>
        /// Records the executed SQL commands, without a database.
        /// </summary>
        private sealed class RecordingSqlExecuter : ISqlExecuter
        {
            private readonly List<(string Sql, object[] Parameters)> _commands = [];

            public int ExecuteSqlRaw(string query, object[] parameters)
            {
                _commands.Add((query, parameters));
                return 0;
            }

            /// <summary>
            /// Returns the first two words and the parameter count of each command, for example "INSERT INTO, parameters: 1".
            /// </summary>
            public string Report() => string.Join("; ", _commands.Select(command =>
                $"{string.Join(" ", command.Sql.Split(' ').Take(2))}, parameters: {command.Parameters?.Length ?? 0}"));

            public List<string> CreatedTables() => _commands.Where(command => !IsInsert(command)).SelectMany(command => ReadIdListTables(command.Sql)).ToList();

            public List<string> InsertedTables() => _commands.Where(IsInsert).SelectMany(command => ReadIdListTables(command.Sql)).ToList();

            public List<List<Guid?>> InsertedIds() => _commands
                .Where(IsInsert)
                .Select(command => command.Parameters.Cast<SqlParameter>().Single(parameter => parameter.ParameterName == "@ids"))
                .Select(parameter => JsonSerializer.Deserialize<List<Guid?>>((string)parameter.Value))
                .ToList();

            /// <summary>
            /// Returns the database type and size of the insert command's parameters, for example "@ids NVarChar size -1".
            /// </summary>
            public string ReportInsertParameterTypes() => string.Join("; ", _commands
                .Where(IsInsert)
                .Select(command => string.Join(", ", command.Parameters.Cast<SqlParameter>().Select(parameter => $"{parameter.ParameterName} {parameter.SqlDbType} size {parameter.Size}"))));

            private static bool IsInsert((string Sql, object[] Parameters) command) => command.Sql.StartsWith("INSERT INTO", StringComparison.Ordinal);

            public Task<int> ExecuteSqlRawAsync(string query, object[] parameters, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public void ExecuteReaderRaw(string query, object[] parameters, Action<DbDataReader> read) => throw new NotImplementedException();
            public Task ExecuteReaderRawAsync(string query, object[] parameters, Action<DbDataReader> read, CancellationToken cancellationToken = default) => throw new NotImplementedException();
            public int GetTransactionInitialState() => throw new NotImplementedException();
            public string CheckTransactionState(int initialState) => throw new NotImplementedException();
            public void GetDbLock(IEnumerable<string> resources, bool wait = true) => throw new NotImplementedException();
            public void ReleaseDbLock(IEnumerable<string> resources) => throw new NotImplementedException();
        }

        /// <summary>
        /// Returns how the SQL query sends the list, for example "IN, parameters: 200", "OPENJSON, parameters: 1" or "#RhetosIdList, parameters: 0".
        /// </summary>
        private static string SummarizeListTranslation(string sql)
        {
            string operation = new[] { "OPENJSON", "#RhetosIdList" }.SingleOrDefault(feature => sql.Contains(feature, StringComparison.Ordinal)) ?? "IN";
            int parameterCount = Regex.Matches(sql, "^DECLARE ", RegexOptions.Multiline).Count;
            return $"{operation}, parameters: {parameterCount}";
        }

        private static List<string> ReadIdListTables(string sql) =>
            Regex.Matches(sql, @"#RhetosIdList\w*")
                .Select(match => match.Value)
                .ToList();

        /// <summary>
        /// Each list has a table with a generated name, for example "#RhetosIdList1". Returns the SQL with "#RhetosIdList" instead.
        /// </summary>
        private static string ReplaceGeneratedTableNames(string sql) =>
            Regex.Replace(sql, @"#RhetosIdList\d+", "#RhetosIdList");

        /// <summary>
        /// Returns the WHERE clause in one line, without the generated part of the table name.
        /// </summary>
        private static string ReadWhereClause(string sql)
        {
            string where = sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..];
            return Regex.Replace(ReplaceGeneratedTableNames(where), @"\s+", " ").Trim();
        }
    }
}
