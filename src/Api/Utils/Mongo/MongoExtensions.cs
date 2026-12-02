// <copyright file="MongoExtensions.cs" company="Defra">
// Copyright (c) Defra. All rights reserved.
// </copyright>

namespace Defra.Livestock.Be4Fe.Api.Utils.Mongo;

using MongoDB.Driver;
using MongoDB.Driver.Authentication.AWS;

public static class MongoExtensions
{
    private static int Initialized;

    public static void Register()
    {
        if (Interlocked.Exchange(ref Initialized, 1) == 1)
        {
            return;
        }

        MongoClientSettings.Extensions.AddAWSAuthentication();
    }
}
