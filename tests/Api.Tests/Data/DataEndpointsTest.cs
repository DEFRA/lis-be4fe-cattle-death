// <copyright file="DataEndpointsTest.cs" company="Defra">
// Copyright (c) Defra. All rights reserved.
// </copyright>

namespace Defra.Livestock.Be4Fe.Api.Tests.Data;

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;
using Defra.Livestock.Be4Fe.Api.Authentication;
using Defra.Livestock.Be4Fe.Api.Middleware.Headers;
using Defra.Livestock.Be4Fe.Api.Services;
using Defra.Livestock.Be4Fe.Api.Tests.Authentication;
using Defra.Livestock.Be4Fe.CattleApi;
using Defra.Livestock.Be4Fe.Models.Data;
using Defra.Livestock.Be4Fe.Models.Lookups.Models;
using Defra.Livestock.Sdk.Core.Exceptions;
using Defra.Livestock.Sdk.Submissions.Models;
using Defra.Livestock.Sdk.Submissions.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ServiceUnavailableException = Defra.Livestock.Be4Fe.CattleApi.ServiceUnavailableException;

/// <summary>
/// Runs the <c>/data</c> endpoints through the real pipeline with the cattle API and submission store stubbed.
/// </summary>
[SuppressMessage("SonarCloud", "S1172", Justification = "interface implementation.")]
[SuppressMessage("SonarCloud", "S1144", Justification = "interface implementation.")]
[SuppressMessage("SonarCloud", "S2325", Justification = "interface implementation.")]
public sealed class DataEndpointsTest : IAsyncDisposable
{
    private const string Cph = "12/345/6789";
    private const string UnallocatedUrl = "/data/12/345/6789/ear-tags/unallocated";
    private const string DamsUrl = "/data/12/345/6789/ear-tags/dams";
    private const string SiresUrl = "/data/12/345/6789/ear-tags/sires";
    private const string AnimalsUrl = "/data/12/345/6789/animals";
    private const string AnimalUrl = "/data/12/345/6789/animals/UK100000000001";

    private readonly DataFactory factory = new();
    private readonly HttpClient client;

    public DataEndpointsTest()
    {
        client = factory.CreateAuthenticatedClient();
    }

    public async ValueTask DisposeAsync()
    {
        client.Dispose();
        await factory.DisposeAsync();
    }

    [Fact]
    public async Task UnallocatedShouldReturnTheEartagsFromTheSource()
    {
        factory.Unallocated.Eartags = Tags("UK123456700001", "UK123456700002");

        using var body = await GetJsonAsync(UnallocatedUrl);

        body.RootElement.GetProperty("cph").GetString().ShouldBe(Cph);
        EartagsIn(body).ShouldBe(["UK123456700001", "UK123456700002"]);
    }

    [Fact]
    public async Task UnallocatedShouldPassTheCphFromTheRouteToTheSource()
    {
        await GetJsonAsync(UnallocatedUrl);

        factory.Unallocated.RequestedCphs.ShouldHaveSingleItem().ShouldBe(Cph);
    }

    [Fact]
    public async Task UnallocatedShouldLeaveOutTagsUsedInTheSubmission()
    {
        factory.Unallocated.Eartags = Tags("UK123456700001", "UK123456700002", "UK123456700003");
        factory.Submissions.Add(Draft("ABC-DEF-GHJ", Cph, "uk 123456 700002"));

        using var body = await GetJsonAsync(UnallocatedUrl + "?submission-id=abc-def-ghj", withToken: true);

        EartagsIn(body).ShouldBe(["UK123456700001", "UK123456700003"]);
    }

    [Fact]
    public async Task UnallocatedShouldReturn401ForASubmissionWithoutAUserToken()
    {
        var response = await client.GetAsync(
            UnallocatedUrl + "?submission-id=ABC-DEF-GHJ",
            TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        body.RootElement.GetProperty("title").GetString().ShouldBe("Unauthorized");
        body.RootElement.GetProperty("type").GetString().ShouldBe("https://httpstatuses.com/401");
        factory.Submissions.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task UnallocatedShouldNeedNoUserTokenWithoutASubmission()
    {
        var response = await client.GetAsync(UnallocatedUrl, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        factory.Submissions.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task UnallocatedShouldPassAKeyDerivedFromTheUserTokenToTheSubmissionService()
    {
        factory.Submissions.Add(Draft("ABC-DEF-GHJ", Cph, "UK123456700001"));

        await GetJsonAsync(UnallocatedUrl + "?submission-id=ABC-DEF-GHJ", withToken: true, subject: "user-1");
        await GetJsonAsync(UnallocatedUrl + "?submission-id=ABC-DEF-GHJ", withToken: true, subject: "user-2");

        factory.Submissions.UserKeys.Count.ShouldBe(2);
        factory.Submissions.UserKeys.ShouldAllBe(key => !string.IsNullOrEmpty(key));
        factory.Submissions.UserKeys.Distinct().Count().ShouldBe(2);
    }

    [Fact]
    public async Task UnallocatedShouldReturn404ForAnUnknownSubmission()
    {
        var response = await GetAsync(UnallocatedUrl + "?submission-id=ABC-DEF-GHJ");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task UnallocatedShouldLookUpTheSubmissionWithinTheCphFromTheRoute()
    {
        factory.Submissions.Add(Draft("ABC-DEF-GHJ", "98/765/4321", "UK123456700001"));

        var response = await GetAsync(UnallocatedUrl + "?submission-id=ABC-DEF-GHJ");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        factory.Submissions.Requests.ShouldHaveSingleItem().ShouldBe((Cph, "ABC-DEF-GHJ"));
        factory.Unallocated.RequestedCphs.ShouldBeEmpty();
    }

    [Fact]
    public async Task UnallocatedShouldReturn404WhenTheHoldingIsUnknown()
    {
        factory.Unallocated.FailWith = new HoldingNotFoundException(Cph);

        var response = await client.GetAsync(UnallocatedUrl, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task DamsShouldSearchTheHoldingForFemalesAndReturnTheirDetails()
    {
        factory.Cattle.Cattle = [Animal("UK100000000001", "Female", "AA", "Aberdeen Angus", new DateOnly(2020, 3, 1))];

        using var body = await GetJsonAsync(DamsUrl);

        var (cph, query) = factory.Cattle.Searches.ShouldHaveSingleItem();
        cph.ShouldBe(Cph);
        query.Sex.ShouldBe("Female");
        body.RootElement.GetProperty("cph").GetString().ShouldBe(Cph);
        var dam = body.RootElement.GetProperty("animals").EnumerateArray().ShouldHaveSingleItem();
        dam.GetProperty("eartag").GetString().ShouldBe("UK100000000001");
        dam.GetProperty("breed").GetString().ShouldBe("Aberdeen Angus");
        dam.GetProperty("breed-code").GetString().ShouldBe("AA");
        dam.GetProperty("date-of-birth").GetString().ShouldBe("2020-03-01");
        dam.GetProperty("sex").GetString().ShouldBe("Female");
    }

    [Fact]
    public async Task SiresShouldSearchTheHoldingForMales()
    {
        factory.Cattle.Cattle = [Animal("UK100000000002", "Male")];

        using var body = await GetJsonAsync(SiresUrl);

        factory.Cattle.Searches.ShouldHaveSingleItem().Query.Sex.ShouldBe("Male");
        body.RootElement.GetProperty("animals").EnumerateArray().ShouldHaveSingleItem()
            .GetProperty("eartag").GetString().ShouldBe("UK100000000002");
    }

    [Fact]
    public async Task AnimalsShouldSearchTheHoldingWithoutFiltersAndReturnEveryAnimal()
    {
        factory.Cattle.Cattle =
        [
            Animal("UK100000000001", "Female", "AA", "Aberdeen Angus", new DateOnly(2020, 3, 1)),
            Animal("UK100000000002", "Male"),
        ];

        using var body = await GetJsonAsync(AnimalsUrl);

        var (cph, query) = factory.Cattle.Searches.ShouldHaveSingleItem();
        cph.ShouldBe(Cph);
        query.IsEmpty.ShouldBeTrue();
        body.RootElement.GetProperty("cph").GetString().ShouldBe(Cph);
        EartagsIn(body, "animals").ShouldBe(["UK100000000001", "UK100000000002"]);
        var first = body.RootElement.GetProperty("animals")[0];
        first.GetProperty("breed").GetString().ShouldBe("Aberdeen Angus");
        first.GetProperty("breed-code").GetString().ShouldBe("AA");
        first.GetProperty("date-of-birth").GetString().ShouldBe("2020-03-01");
        first.GetProperty("sex").GetString().ShouldBe("Female");
    }

    [Fact]
    public async Task AnimalsShouldReturnAnEmptyListWhenTheHoldingHasNoCattle()
    {
        using var body = await GetJsonAsync(AnimalsUrl);

        body.RootElement.GetProperty("cph").GetString().ShouldBe(Cph);
        body.RootElement.GetProperty("animals").GetArrayLength().ShouldBe(0);
    }

    [Fact]
    public async Task AnimalShouldSearchTheHoldingByEartagAndReturnTheAnimal()
    {
        factory.Cattle.Cattle = [Animal("UK100000000001", "Female", "AA", "Aberdeen Angus", new DateOnly(2020, 3, 1))];

        using var body = await GetJsonAsync(AnimalUrl);

        var (cph, query) = factory.Cattle.Searches.ShouldHaveSingleItem();
        cph.ShouldBe(Cph);
        query.Eartag.ShouldBe("UK100000000001");
        body.RootElement.GetProperty("eartag").GetString().ShouldBe("UK100000000001");
        body.RootElement.GetProperty("breed").GetString().ShouldBe("Aberdeen Angus");
        body.RootElement.GetProperty("breed-code").GetString().ShouldBe("AA");
        body.RootElement.GetProperty("date-of-birth").GetString().ShouldBe("2020-03-01");
        body.RootElement.GetProperty("sex").GetString().ShouldBe("Female");
    }

    [Fact]
    public async Task AnimalShouldReturnTheMatchingAnimalWhenTheCattleApiReturnsOthers()
    {
        factory.Cattle.Cattle =
        [
            Animal("UK100000000011", "Male"),
            Animal("uk 100000 000001", "Female"),
        ];

        using var body = await GetJsonAsync(AnimalUrl);

        body.RootElement.GetProperty("eartag").GetString().ShouldBe("uk 100000 000001");
    }

    [Fact]
    public async Task AnimalShouldReturn404WhenNoAnimalOnTheHoldingHasTheEartag()
    {
        factory.Cattle.Cattle = [Animal("UK100000000011", "Male")];

        var response = await client.GetAsync(AnimalUrl, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("/data/1/2/3/ear-tags/unallocated")]
    [InlineData("/data/aa/bbb/cccc/ear-tags/unallocated")]
    [InlineData("/data/1/2/3/ear-tags/dams")]
    [InlineData("/data/1/2/3/ear-tags/sires")]
    [InlineData("/data/1/2/3/animals")]
    [InlineData("/data/1/2/3/animals/UK100000000001")]
    public async Task EndpointsShouldRejectAnInvalidCph(string url)
    {
        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        factory.Unallocated.RequestedCphs.ShouldBeEmpty();
        factory.Cattle.Searches.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(DamsUrl)]
    [InlineData(SiresUrl)]
    [InlineData(AnimalsUrl)]
    [InlineData(AnimalUrl)]
    public async Task CattleEndpointsShouldReturn404WhenTheHoldingIsUnknown(string url)
    {
        factory.Cattle.FailWith = new HoldingNotFoundException(Cph);

        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData(DamsUrl)]
    [InlineData(SiresUrl)]
    [InlineData(AnimalsUrl)]
    [InlineData(AnimalUrl)]
    public async Task CattleEndpointsShouldReturn503WhenTheCattleApiIsUnavailable(string url)
    {
        factory.Cattle.FailWith = new ServiceUnavailableException("down", new HttpRequestException());

        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
    }

    [Theory]
    [InlineData(UnallocatedUrl)]
    [InlineData(DamsUrl)]
    [InlineData(SiresUrl)]
    [InlineData(AnimalsUrl)]
    [InlineData(AnimalUrl)]
    public async Task EndpointsShouldRequireAnApiKey(string url)
    {
        using var anonymous = factory.CreateClient();
        anonymous.DefaultRequestHeaders.Add(RequestHeaderNames.CorrelationId, "corr-data-test");

        var response = await anonymous.GetAsync(url, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(UnallocatedUrl)]
    [InlineData(DamsUrl)]
    [InlineData(SiresUrl)]
    [InlineData(AnimalsUrl)]
    [InlineData(AnimalUrl)]
    public async Task EndpointsShouldRequireACorrelationId(string url)
    {
        using var noCorrelation = factory.CreateClient();
        noCorrelation.DefaultRequestHeaders.Add(RequestHeaderNames.ApiKey, DataFactory.ApiKey);

        var response = await noCorrelation.GetAsync(url, TestContext.Current.CancellationToken);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    private static List<UnallocatedEarTag> Tags(params string[] eartags) =>
        eartags.Select(eartag => new UnallocatedEarTag { Eartag = eartag }).ToList();

    private static List<string?> EartagsIn(JsonDocument body, string property = "eartags") =>
        body.RootElement.GetProperty(property).EnumerateArray().Select(item => item.GetProperty("eartag").GetString())
            .ToList();

    private static CattleSummary Animal(
        string eartag,
        string sex,
        string? breedCode = null,
        string? breedName = null,
        DateOnly? dateOfBirth = null) => new()
        {
            CattleId = eartag,
            Eartag = eartag,
            Breed = breedName ?? string.Empty,
            BreedCode = breedCode,
            BreedName = breedName,
            DateOfBirth = dateOfBirth,
            Sex = sex,
            Status = "Alive",
        };

    private static (string Cph, SubmissionResponse Submission)
        Draft(string submissionId, string cph, params string[] animalIds) => (cph, new()
        {
            SubmissionId = submissionId,
            AnimalCount = animalIds.Length,
            Animals = animalIds.Select(id => new SubmissionAnimalSummary { AnimalId = id, Status = ItemStatus.Draft })
            .ToList(),
            Status = SubmissionStatus.Draft,
            CreatedDate = DateTime.UtcNow,
        });

    private Task<HttpResponseMessage> GetAsync(string url, string subject = "user-1")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Add(TestUserToken.HeaderName, TestUserToken.Create(subject));
        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private async Task<JsonDocument> GetJsonAsync(string url, bool withToken = false, string subject = "user-1")
    {
        var response = withToken
            ? await GetAsync(url, subject)
            : await client.GetAsync(url, TestContext.Current.CancellationToken);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    private sealed class DataFactory(bool stubUnallocated = true) : ApiFactory
    {
        public const string ApiKey = "test-api-key";

        public StubUnallocatedEarTagSource Unallocated { get; } = new();

        public StubCattleHoldingClient Cattle { get; } = new();

        public StubSubmissionService Submissions { get; } = new();

        public HttpClient CreateAuthenticatedClient()
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add(RequestHeaderNames.ApiKey, ApiKey);
            client.DefaultRequestHeaders.Add(RequestHeaderNames.CorrelationId, "corr-data-test");
            return client;
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            base.ConfigureWebHost(builder);
            builder.UseSetting($"{ApiKeyAuthenticationOptions.SectionName}:Keys:0", ApiKey);
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ICattleHoldingClient>();
                services.RemoveAll<ISubmissionService>();
                services.AddSingleton<ICattleHoldingClient>(Cattle);
                services.AddSingleton<ISubmissionService>(Submissions);

                if (stubUnallocated)
                {
                    services.RemoveAll<IUnallocatedEarTagSource>();
                    services.AddSingleton<IUnallocatedEarTagSource>(Unallocated);
                }
            });
        }
    }

    private sealed class StubUnallocatedEarTagSource : IUnallocatedEarTagSource
    {
        public IReadOnlyCollection<UnallocatedEarTag> Eartags { get; set; } = [];

        public Exception? FailWith { get; set; }

        public List<string> RequestedCphs { get; } = [];

        public Task<IReadOnlyCollection<UnallocatedEarTag>> GetUnallocatedEarTagAsync(
            string cph,
            CancellationToken cancellationToken = default)
        {
            RequestedCphs.Add(cph);

            if (FailWith is not null)
            {
                throw FailWith;
            }

            return Task.FromResult(Eartags);
        }
    }

    private sealed class StubCattleHoldingClient : ICattleHoldingClient
    {
        public IReadOnlyCollection<CattleSummary> Cattle { get; set; } = [];

        public Exception? FailWith { get; set; }

        public List<(string Cph, CattleSearchQuery Query)> Searches { get; } = [];

        public Task<IReadOnlyCollection<CattleSummary>> SearchCattleAsync(
            string cph,
            CattleSearchQuery query,
            CancellationToken cancellationToken = default)
        {
            Searches.Add((cph, query));

            if (FailWith is not null)
            {
                throw FailWith;
            }

            return Task.FromResult(Cattle);
        }
    }

    /// <summary>
    /// Stands in for the submissions SDK, which finds a submission only within its own CPH and matches ids case-insensitively.
    /// </summary>
    private sealed class StubSubmissionService : ISubmissionService
    {
        private readonly List<(string Cph, SubmissionResponse Submission)> submissions = [];

        public List<(string Cph, string SubmissionId)> Requests { get; } = [];

        public List<string> UserKeys { get; } = [];

        public void Add((string Cph, SubmissionResponse Submission) submission) => submissions.Add(submission);

        public Task<SubmissionResponse> GetSubmissionAsync(
            string cph,
            string userKey,
            string submissionId,
            CancellationToken cancellationToken = default)
        {
            Requests.Add((cph, submissionId));
            UserKeys.Add(userKey);

            var match = submissions.FirstOrDefault(s =>
                s.Cph == cph && string.Equals(
                    s.Submission.SubmissionId,
                    submissionId,
                    StringComparison.OrdinalIgnoreCase));

            return match.Submission is null
                ? throw new NotFoundException($"Submission '{submissionId}' was not found.")
                : Task.FromResult(match.Submission);
        }

        public Task UpsertPropertiesAsync(string cph, string userKey, string submissionId, SubmissionPropertiesRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubmissionResponse> GetDraftAsync(string cph, string userKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubmissionResponse> ReplaceDraftAsync(string cph, string userKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteSubmissionAsync(string cph, string userKey, string submissionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubmissionListResponse> ListAsync(string cph, string userKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubmissionResponse> StartAsync(string cph, string userKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<SubmissionResponse> StartAsync(string cph, string userKey, string? key, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<AnimalResponse> GetAnimalAsync(
            string cph,
            string userKey,
            string submissionId,
            string animalId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task UpsertAnimalAsync(
            string cph,
            string userKey,
            string submissionId,
            string animalId,
            AnimalRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task DeleteAnimalAsync(
            string cph,
            string userKey,
            string submissionId,
            string animalId,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task SubmitAsync(string cph, string userKey, string submissionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
