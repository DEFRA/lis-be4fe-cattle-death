// <copyright file="TestUserToken.cs" company="Defra">
// Copyright (c) Defra. All rights reserved.
// </copyright>

namespace Defra.Livestock.Be4Fe.Api.Tests.Authentication;

using System.Text;
using System.Text.Json;
using Defra.Livestock.Sdk.Submissions.Services;

/// <summary>
/// Builds the unsigned hub user token the endpoints read the user key from. It is decoded only, never verified.
/// </summary>
internal static class TestUserToken
{
    public const string HeaderName = HubTokenUserKey.HeaderName;

    public static string Create(string subject = "user-1") =>
        $"{Encode(new { alg = "none" })}.{Encode(new { iss = "https://hub.test", sub = subject })}.x";

    public static void AddTo(HttpClient client, string subject = "user-1") =>
        client.DefaultRequestHeaders.Add(HeaderName, Create(subject));

    private static string Encode(object value) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value)))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
