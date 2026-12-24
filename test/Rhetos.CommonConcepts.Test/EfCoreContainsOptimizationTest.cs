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

extern alias EfCore;

using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos.CommonConcepts.Test.Mocks;
using Rhetos.CommonConcepts.Test.Tools;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.TestCommon;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Rhetos.CommonConcepts.Test
{
    /// <summary>
    /// EF Core implementation of <see cref="IOrmUtility.WhereContains"/> and <see cref="IOrmUtility.OptimizeContains(IQueryable, Expression)"/>.
    /// </summary>
    [TestClass]
    public class EfCoreContainsOptimizationTest
    {
        private static readonly IOrmUtility OrmUtility = new EfCoreOrmUtility();

        [TestMethod]
        [DataRow(199)]
        [DataRow(200)]
        public void WhereContainsInMemoryQuery(int idCount)
        {
            var items = CreateItems(idCount + 1);
            var requestedItems = items.Take(idCount).ToList();

            var filtered = OrmUtility.WhereContains(items.AsQueryable(), requestedItems.Select(item => item.ID).ToList(), item => item.ID);

            CollectionAssert.AreEqual(requestedItems, filtered.ToList());
        }

        [TestMethod]
        [DataRow(199, "IN, parameters: 200")] // EF Core default translation: one parameter per ID, padded to a multiple of 50 in this range.
        [DataRow(200, "OPENJSON, parameters: 1")]
        public void WhereContainsSqlServerTranslation(int idCount, string expectedTranslation)
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateItems(idCount).Select(item => item.ID).ToList();

            string sql = OrmUtility.WhereContains(dbContext.Items, ids, item => item.ID).ToQueryString();

            Assert.AreEqual(expectedTranslation, SummarizeListTranslation(sql), sql);
        }

        [TestMethod]
        public void GenericInFilterInMemoryQuery()
        {
            var items = CreateItems(201);
            var requestedItems = items.Take(200).ToList();
            var query = items.AsQueryable();
            var predicate = CreateGenericInFilterPredicate(nameof(Item.ID), requestedItems.Select(item => item.ID).ToList());

            var optimizedPredicate = OrmUtility.OptimizeContains(query, predicate);

            Assert.AreSame(predicate, optimizedPredicate);
            CollectionAssert.AreEqual(requestedItems, query.Where((Expression<Func<Item, bool>>)optimizedPredicate).ToList());
        }

        [TestMethod]
        [DataRow(nameof(Item.ID), "In", 199, "IN, parameters: 200")]
        [DataRow(nameof(Item.ID), "In", 200, "OPENJSON, parameters: 1")]
        [DataRow(nameof(Item.ID), "NotIn", 200, "OPENJSON, parameters: 1")]
        [DataRow(nameof(Item.ParentID), "In", 200, "OPENJSON, parameters: 1")]
        [DataRow(nameof(Item.Name), "In", 300, "IN, parameters: 300")] // Only lists of IDs are sent as one collection parameter.
        public void GenericInFilterSqlServerTranslation(string property, string operation, int valueCount, string expectedTranslation)
        {
            using var dbContext = new SqlServerDbContext();
            var predicate = CreateGenericInFilterPredicate(property, CreateInFilterValues(property, valueCount), operation);

            var optimizedPredicate = (Expression<Func<Item, bool>>)OrmUtility.OptimizeContains(dbContext.Items, predicate);

            string sql = dbContext.Items.Where(optimizedPredicate).ToQueryString();
            Assert.AreEqual(expectedTranslation, SummarizeListTranslation(sql), sql);
        }

        [TestMethod]
        public void GenericRepositorySqlServerTranslation()
        {
            using var dbContext = new SqlServerDbContext();
            var repository = new TestGenericRepository<Item, Item>(new ItemRepository(dbContext), OrmUtility);
            var ids = CreateItems(200).Select(item => item.ID).ToList();
            var genericInFilter = new FilterCriteria(nameof(Item.ID), "In", ids);

            var queries = new (string Name, IEnumerable<Item> Query)[]
            {
                ("Query(generic In)", repository.Query(genericInFilter)),
                ("Query(ids)", repository.Query(ids)),
                ("FilterOrQuery(query, generic In)", repository.FilterOrQuery(dbContext.Items, genericInFilter)),
                ("FilterOrQuery(query, ids)", repository.FilterOrQuery(dbContext.Items, ids)),
            };

            Assert.AreEqual(
                string.Join(Environment.NewLine, queries.Select(query => $"{query.Name}: OPENJSON, parameters: 1")),
                string.Join(Environment.NewLine, queries.Select(query => $"{query.Name}: {SummarizeListTranslation(((IQueryable)query.Query).ToQueryString())}")));
        }

        /// <summary>
        /// The filters that copy the IDs read them once, when the query is created. The other filters read them on each execution.
        /// </summary>
        [TestMethod]
        [DataRow(199)]
        [DataRow(200)]
        public void ReadCountOfIdsInUnreadSequence(int idCount)
        {
            using var dbContext = new SqlServerDbContext();
            var repository = new TestGenericRepository<Item, Item>(new ItemRepository(dbContext), OrmUtility);

            const string readOnEachExecution = "0, 1, 2";
            const string readWhenCreated = "1, 1, 1";
            var filters = new (string Name, Func<IEnumerable<Guid>, IEnumerable<Item>> CreateQuery, string ExpectedReads)[]
            {
                ("OptimizeContains", ids => WhereOptimized(dbContext.Items, item => ids.Contains(item.ID)), readOnEachExecution),
                ("In", ids => repository.Query(new FilterCriteria(nameof(Item.ID), "In", ids)), readOnEachExecution),
                ("NotIn", ids => repository.Query(new FilterCriteria(nameof(Item.ID), "NotIn", ids)), readOnEachExecution),
                ("In, nullable property", ids => repository.Query(new FilterCriteria(nameof(Item.ParentID), "In", ids)), readWhenCreated),
                ("NotIn, nullable property", ids => repository.Query(new FilterCriteria(nameof(Item.ParentID), "NotIn", ids)), readWhenCreated),
                ("Query(ids)", ids => repository.Query(ids), readWhenCreated),
                ("FilterOrQuery(query, ids)", ids => repository.FilterOrQuery(dbContext.Items, ids), readWhenCreated),
            };

            var report = new List<string>();
            foreach (var filter in filters)
            {
                var ids = new CountingSequence(CreateItems(idCount).Select(item => item.ID).ToList());

                var query = (IQueryable)filter.CreateQuery(ids);
                int readsAfterCreating = ids.ReadCount;
                query.ToQueryString();
                int readsAfterFirstExecution = ids.ReadCount;
                query.ToQueryString();

                report.Add($"{filter.Name}: {readsAfterCreating}, {readsAfterFirstExecution}, {ids.ReadCount}");
            }

            Assert.AreEqual(
                string.Join(Environment.NewLine, filters.Select(filter => $"{filter.Name}: {filter.ExpectedReads}")),
                string.Join(Environment.NewLine, report));
        }

        [TestMethod]
        public void IdsAreReadForEachPlaceInQuery()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = new CountingSequence(CreateItems(3).Select(item => item.ID).ToList());
            var filtered = WhereOptimized(dbContext.Items, item => ids.Contains(item.ID));

            filtered.Union(filtered).ToQueryString();

            Assert.AreEqual(2, ids.ReadCount);
        }

        [TestMethod]
        public void WhereContainsReadsListOnEachExecution()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateItems(200).Select(item => item.ID).ToList();
            var filtered = OrmUtility.WhereContains(dbContext.Items, ids, item => item.ID);

            ids.RemoveAt(0);
            Assert.AreEqual("IN, parameters: 200", SummarizeListTranslation(filtered.ToQueryString()));

            ids.Add(Guid.NewGuid());
            Assert.AreEqual("OPENJSON, parameters: 1", SummarizeListTranslation(filtered.ToQueryString()));
        }

        [TestMethod]
        [DataRow(199)]
        [DataRow(200)]
        public void OptimizeContainsReadsReassignedList(int idCount)
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateIds(idCount);
            var filtered = WhereOptimized(dbContext.Items, item => ids.Contains(item.ID));

            ids = CreateIds(idCount);

            CollectionAssert.AreEquivalent(ids, FindSentIds(filtered));
        }

        [TestMethod]
        [DataRow(199)]
        [DataRow(200)]
        public void OptimizeContainsReadsReassignedHashSet(int idCount)
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateIds(idCount).ToHashSet();
            var filtered = WhereOptimized(dbContext.Items, item => ids.Contains(item.ID));

            ids = CreateIds(idCount).ToHashSet();

            CollectionAssert.AreEquivalent(ids.ToList(), FindSentIds(filtered));
        }

        [TestMethod]
        public void OptimizeContainsOnImmutableArray()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateIds(200).ToImmutableArray();

            var filtered = WhereOptimized(dbContext.Items, item => ids.Contains(item.ID));

            CollectionAssert.AreEquivalent(ids.ToList(), FindSentIds(filtered));
        }

        [TestMethod]
        public void OptimizeContainsReadsReassignedListOfOtherSize()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateIds(201);
            var filtered = WhereOptimized(dbContext.Items, item => ids.Contains(item.ID));

            foreach (int idCount in new[] { 3, 202 })
            {
                ids = CreateIds(idCount);
                CollectionAssert.AreEquivalent(ids, FindSentIds(filtered), $"{idCount} IDs");
            }
        }

        [TestMethod]
        public void IdCollectionTypes()
        {
            using var dbContext = new SqlServerDbContext();
            var repository = new TestGenericRepository<Item, Item>(new ItemRepository(dbContext), OrmUtility);
            var ids = CreateItems(200).Select(item => item.ID).ToList();

            var collections = new (string Name, IEnumerable<Guid> Ids)[]
            {
                ("List", ids),
                ("array", ids.ToArray()),
                ("HashSet", ids.ToHashSet()),
                ("unevaluated sequence", ids.Select(id => id)),
            };

            Assert.AreEqual(
                string.Join(Environment.NewLine, collections.Select(collection => $"{collection.Name}: OPENJSON, parameters: 1")),
                string.Join(Environment.NewLine, collections.Select(collection => $"{collection.Name}: {SummarizeListTranslation(repository.Query(new FilterCriteria(nameof(Item.ID), "In", collection.Ids)).ToQueryString())}")));
        }

        [TestMethod]
        public void IdsFromEfCoreQueryStaySubquery()
        {
            using var dbContext = new SqlServerDbContext();
            var repository = new TestGenericRepository<Item, Item>(new ItemRepository(dbContext), OrmUtility);
            IEnumerable<Guid> ids = dbContext.Items.Where(item => item.Name == "a").Select(item => item.ID);

            var queries = new (string Name, IQueryable Query)[]
            {
                ("OptimizeContains", WhereOptimized(dbContext.Items, item => ids.Contains(item.ID))),
                ("In", repository.Query(new FilterCriteria(nameof(Item.ID), "In", ids))),
                ("In, nullable property", repository.Query(new FilterCriteria(nameof(Item.ParentID), "In", ids))),
            };

            string summarizeSubquery(string sql) => $"subquery {sql.Contains("FROM [Items] AS [i0]", StringComparison.Ordinal)}, {SummarizeListTranslation(sql)}";
            Assert.AreEqual(
                string.Join(Environment.NewLine, queries.Select(query => $"{query.Name}: subquery True, IN, parameters: 0")),
                string.Join(Environment.NewLine, queries.Select(query => $"{query.Name}: {summarizeSubquery(query.Query.ToQueryString())}")));
        }

        [TestMethod]
        public void ApplicationEfParameterIsNotReplaced()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateItems(200).Select(item => item.ID).ToList();
            Expression<Func<Item, bool>> predicate = item => EF.Parameter(ids).Contains(item.ID);

            Assert.AreSame(predicate, OrmUtility.OptimizeContains(dbContext.Items, predicate));
        }

        [TestMethod]
        public void ObsoleteShortcutSendsJson()
        {
            using var dbContext = new SqlServerDbContext();
            var ids = CreateItems(200).Select(item => item.ID).ToList();

#pragma warning disable CS0618 // Type or member is obsolete
            string sql = EfCore::Rhetos.Dom.DefaultConcepts.EFExpression.WhereContains(dbContext.Items, ids, item => item.ID).ToQueryString();
#pragma warning restore CS0618 // Type or member is obsolete

            Assert.AreEqual("OPENJSON, parameters: 1", SummarizeListTranslation(sql), sql);
        }

        [TestMethod]
        public void WhereContainsPostgreSqlTranslation()
        {
            using var dbContext = new PostgreSqlDbContext();
            var ids = CreateItems(200).Select(item => item.ID).ToList();

            using var command = OrmUtility.WhereContains(dbContext.Items, ids, item => item.ID).CreateDbCommand();

            TestUtility.AssertContains(command.CommandText, "= ANY (@");
            Assert.AreEqual(1, command.Parameters.Count);
            CollectionAssert.AreEqual(ids, ((IEnumerable<Guid>)command.Parameters[0].Value).ToList());
        }

        [TestMethod]
        [DataRow(nameof(Item.ID), "NotIn", false)]
        [DataRow(nameof(Item.ParentID), "In", false)]
        [DataRow(nameof(Item.ParentID), "NotIn", false)]
        [DataRow(nameof(Item.ParentID), "In", true)]
        [DataRow(nameof(Item.ParentID), "NotIn", true)]
        public void GenericInFilterPostgreSqlTranslationSameAsEfCore(string property, string operation, bool listContainsNull)
        {
            object values = listContainsNull
                ? CreateIds(200).Select(id => (Guid?)id).Append(null).ToList()
                : CreateIds(200);
            var predicate = (Expression<Func<Item, bool>>)CreateGenericInFilterPredicate(property, values, operation);

            foreach (bool useRelationalNulls in new[] { false, true })
            {
                using var dbContext = new PostgreSqlDbContext(useRelationalNulls);

                Assert.AreEqual(
                    DescribePostgreSqlCommand(dbContext.Items.Where(predicate)),
                    DescribePostgreSqlCommand(WhereOptimized(dbContext.Items, predicate)),
                    $"{nameof(useRelationalNulls)}: {useRelationalNulls}");
            }
        }

        public class Item : IEntity
        {
            public Guid ID { get; set; }
            public Guid? ParentID { get; set; }
            public string Name { get; set; }
        }

        private static List<Item> CreateItems(int count) =>
            Enumerable.Range(0, count).Select(_ => new Item { ID = Guid.NewGuid() }).ToList();

        private static List<Guid> CreateIds(int count) =>
            CreateItems(count).Select(item => item.ID).ToList();

        private static object CreateInFilterValues(string property, int count) =>
            property == nameof(Item.Name)
                ? Enumerable.Range(0, count).Select(index => "name" + index).ToList()
                : CreateItems(count).Select(item => item.ID).ToList();

        private static Expression<Func<Item, bool>> CreateGenericInFilterPredicate(string property, object values, string operation = "In") =>
            Factory.CreateGenericFilterHelper(new DataStructureReadParametersStub(), OrmUtility)
                .ToExpression<Item>([new PropertyFilter { Property = property, Operation = operation, Value = values }]);

        /// <summary>
        /// A repository without filter methods, so the generic repository applies the generic filters to the query.
        /// </summary>
        private sealed class ItemRepository(SqlServerDbContext dbContext) : IRepository
        {
            public IQueryable<Item> Query() => dbContext.Items;
        }

        private static IQueryable<Item> WhereOptimized(IQueryable<Item> query, Expression<Func<Item, bool>> predicate) =>
            query.Where((Expression<Func<Item, bool>>)OrmUtility.OptimizeContains(query, predicate));

        /// <summary>
        /// An unevaluated sequence that counts how many times it is read.
        /// </summary>
        private sealed class CountingSequence(List<Guid> ids) : IEnumerable<Guid>
        {
            public int ReadCount { get; private set; }

            public IEnumerator<Guid> GetEnumerator()
            {
                ReadCount++;
                return ids.GetEnumerator();
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>
        /// Translates queries to SQL without connecting to the database.
        /// </summary>
        private abstract class OfflineDbContext : DbContext
        {
            public DbSet<Item> Items => Set<Item>();
        }

        private sealed class PostgreSqlDbContext(bool useRelationalNulls = false) : OfflineDbContext
        {
            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
                optionsBuilder.UseNpgsql("Host=NotConnected", npgsqlOptions => npgsqlOptions.UseRelationalNulls(useRelationalNulls));
        }

        private sealed class SqlServerDbContext : OfflineDbContext
        {
            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
                optionsBuilder.UseSqlServer("Server=NotConnected");
        }

        /// <summary>
        /// Returns how the SQL query sends the list, for example "IN, parameters: 200" or "OPENJSON, parameters: 1".
        /// </summary>
        private static string SummarizeListTranslation(string sql)
        {
            string operation = sql.Contains("OPENJSON", StringComparison.Ordinal) ? "OPENJSON" : "IN";
            int parameterCount = Regex.Matches(sql, "^DECLARE @", RegexOptions.Multiline).Count;
            return $"{operation}, parameters: {parameterCount}";
        }

        /// <summary>
        /// Returns the distinct IDs in the query parameters. EF Core pads a small list by repeating its last ID.
        /// </summary>
        private static List<Guid> FindSentIds(IQueryable query) =>
            Regex.Matches(query.ToQueryString(), "[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}", RegexOptions.IgnoreCase)
                .Select(match => Guid.Parse(match.Value))
                .Distinct()
                .ToList();

        /// <summary>
        /// Returns the SQL without the parameter name, which EF Core takes from the C# expression, and the list in the parameter.
        /// </summary>
        private static string DescribePostgreSqlCommand(IQueryable query)
        {
            using var command = query.CreateDbCommand();
            var list = ((IEnumerable)command.Parameters[0].Value).Cast<Guid?>();
            return $"{Regex.Replace(command.CommandText, @"@\w+", "@list")}, parameters: {command.Parameters.Count}, list: {string.Join(" ", list.Select(id => id?.ToString() ?? "null"))}";
        }
    }
}
