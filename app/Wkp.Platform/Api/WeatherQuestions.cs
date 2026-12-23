using System.Security.Claims;
using Npgsql;
using Wkp.Platform.Climate;
using Wkp.Platform.Forecasts;
using Wkp.Platform.Hosting;

namespace Wkp.Platform.Api;

/// <param name="Lang">The language of the texts: 'en' or 'de'.</param>
public sealed record WeatherQuery(IReadOnlyList<WeatherQuestion>? Questions, string? Lang = null);

/// <summary>Why one of several questions has no answer.</summary>
public sealed record QuestionError(int Status, string Code, string Detail);

/// <summary>Either the answer or the error.</summary>
public sealed record QuestionResult(WeatherAnswer? Answer, QuestionError? Error);

/// <param name="Results">In the order of the questions.</param>
public sealed record WeatherQueryAnswer(IReadOnlyList<QuestionResult> Results);

/// <summary>Answers several questions about the weather in one request. One that fails does not concern the others.</summary>
public sealed class WeatherQuestions(PlaceWeather weather, Turns turns, ILogger<WeatherQuestions> log)
{
    private const int MaxQuestions = 50;

    /// <summary>So many of them are answered at the same time. The others wait here and not in the queue for all.</summary>
    private const int Parallel = 4;

    public async Task<WeatherQueryAnswer> Answer(WeatherQuery query, Language language, ClaimsPrincipal user, CancellationToken cancellationToken)
    {
        if (query.Questions is not { Count: >= 1 and <= MaxQuestions } questions)
        {
            throw ProblemException.Invalid($"'questions' must have 1 to {MaxQuestions} questions.");
        }

        var results = new QuestionResult[questions.Count];
        await System.Threading.Tasks.Parallel.ForAsync(
            0, results.Length, new ParallelOptions { MaxDegreeOfParallelism = Parallel, CancellationToken = cancellationToken }, async (i, cancellation) =>
            {
                try
                {
                    using var turn = await turns.Take(user, cancellation);
                    results[i] = new(await weather.Answer(questions[i], language, cancellation), null);
                }
                catch (Exception exception) when (exception is ProblemException or NpgsqlException && !cancellation.IsCancellationRequested)
                {
                    var problem = ApiErrors.Translate(exception, log);
                    results[i] = new(null, new(problem.Status, problem.Code, problem.Message));
                }
            });
        return new(results);
    }
}
