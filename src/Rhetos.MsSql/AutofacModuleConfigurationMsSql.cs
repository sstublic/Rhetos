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
using Autofac.Core;
using Microsoft.EntityFrameworkCore;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.EfCore;
using Rhetos.Extensibility;
using Rhetos.MsSql.SqlResources;
using Rhetos.SqlResources;
using System;
using System.ComponentModel.Composition;
using System.Data.Common;

namespace Rhetos.MsSql
{
    [Export(typeof(Module))]
    [ExportMetadata(MefProvider.DependsOn, typeof(AutofacModuleConfigurationEfCore))] // Overrides the IOrmUtility registration from that class.
    public class AutofacModuleConfigurationMsSql : Module
    {
        protected override void Load(ContainerBuilder builder)
        {
            // SqlClientFactory.Instance is null at this point (Autofac Module Load), is expected to get initialized later.
            builder.Register<DbProviderFactory>(context => SqlClientFactory.Instance).SingleInstance();

            ExecutionStage stage = builder.GetRhetosExecutionStage();

            if (stage.IsBuildTime)
            {
                builder.RegisterType<MsSqlResourcesPlugin>().As<ISqlResourcesPlugin>().SingleInstance();
            }

            if (stage.IsRuntime)
            {
                // CommonConcepts:
                // It uses the DbContext, so it has the same lifetime.
                builder.RegisterType<MsSqlOrmUtility>()
                    .As<IOrmUtility>()
                    .WithParameter(ResolvedParameter.ForKeyed<Lazy<DbContext>>(DbContextCodeGenerator.EntityFrameworkContextKey))
                    .InstancePerLifetimeScope();
            }

            base.Load(builder);
        }
    }
}