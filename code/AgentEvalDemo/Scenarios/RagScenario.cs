using System.Text.Json;
using AgentEval.Core;
using AgentEval.Embeddings;
using AgentEval.Metrics.RAG;
using AgentEval.Metrics.Retrieval;
using AgentEval.Prompts;
using AgentEvalDemo.Infrastructure;
using Microsoft.Extensions.AI;
using Spectre.Console;

namespace AgentEvalDemo.Scenarios;

/// <summary>
/// Feature: RAG metrics. A RAG answer fails in one of two places: the retriever brings the wrong documents, or the
/// model ignores or invents what it was given. Each stage gets its own metrics, so a red result says which stage to
/// fix. Recall@K and MRR score the retriever for free; faithfulness, relevance and correctness need a judge model;
/// the embedding metrics are cheap but only measure topical closeness. Every metric is also shown a bad input, to
/// prove that it can fail.
/// </summary>
public sealed class RagScenario : IScenario
{
    private const string Question =
        "I have a Standard ticket but I cannot come. How much money do I get back if I cancel 10 days before the conference?";

    private const string GroundTruth =
        "Cancelling 10 days before the conference is refunded at 50%, so a Standard ticket of EUR 120 gets EUR 60 back.";

    private const string HallucinatedAnswer =
        "You get a full refund of EUR 120, because the organisers always refund until the day before, and you also receive a free VIP pass for next year.";

    private const string OffTopicAnswer =
        "The wifi network is called Conf-Guest and the password is printed on the back of the badge.";

    private static readonly string[] RelevantIds = ["refunds", "tickets"];

    private static readonly Document[] KnowledgeBase =
    [
        new("tickets", "There are three ticket types: Standard (EUR 120), Student (EUR 60, a valid student card must be shown at the entrance) and Online (EUR 30, live streaming only, no access to the rooms)."),
        new("refunds", "A ticket is refunded in full when it is cancelled at least 14 days before the conference. Between 14 and 3 days before, 50% of the price is refunded. Less than 3 days before there is no refund, but the ticket can be transferred to another person."),
        new("schedule", "Doors open at 08:30. The first session starts at 10:00 and the last one ends at 17:30. Lunch is served in the hall from 13:00 to 14:30."),
        new("wifi", "Attendees get free wifi. The network is called Conf-Guest and the password is printed on the back of the badge."),
        new("recordings", "The sessions in Room A are recorded and published on the conference YouTube channel within 7 days. The sessions in Rooms B, C and D are not recorded."),
        new("accessibility", "All the rooms are step-free. Room A has a hearing loop and live captions, and wheelchair spaces are reserved in the first row."),
        new("conduct", "The conference follows a code of conduct. Harassment of any kind means expulsion without a refund. Incidents can be reported at the information desk or to any member of staff wearing a green T-shirt."),
        new("parking", "There is no parking at the venue. The nearest public car park is a 10-minute walk away and the metro station is 5 minutes away on foot."),
    ];

    // One question per document, to measure the retriever on more than a single example.
    private static readonly (string Question, string RelevantId)[] RetrievalSet =
    [
        ("How much is the Student ticket and what do I have to show at the entrance?", "tickets"),
        ("Can I get my money back if I cancel ten days before the conference?", "refunds"),
        ("At what time do the doors open?", "schedule"),
        ("What is the wifi password?", "wifi"),
        ("Will the talks in Room B be recorded?", "recordings"),
        ("Is there a hearing loop for deaf attendees?", "accessibility"),
        ("Who do I tell if someone is harassing me?", "conduct"),
        ("Where can I leave my car?", "parking"),
    ];

    public string Id => "rag";

    public string Title => "RAG evaluation";

    public string Summary => "Score the retriever and the generator separately, so a red metric says which one to fix.";

    public bool RequiresModel => false;

    public async Task RunAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        context.Heading("The case under test");
        context.Info($"Question: {Question}");
        context.Info($"Ground truth: {GroundTruth}");
        context.Info($"Documents needed to answer it: {string.Join(" and ", RelevantIds)} (out of {KnowledgeBase.Length} in the knowledge base).");

        await ScoreRankingsAsync(context, cancellationToken);

        if (!context.HasModels)
        {
            context.Skip("Retrieval with a real embedding model", "needs Azure OpenAI settings with AOAI_EMBEDDING_MODEL");
            context.Skip("Generation metrics scored by a judge model", "needs Azure OpenAI settings");
            return;
        }

        if (context.Models.HasEmbeddings)
        {
            await ScoreRetrieverAsync(context, context.Models.CreateEmbeddings(), cancellationToken);
        }
        else
        {
            context.Skip("Retrieval with a real embedding model", "set AOAI_EMBEDDING_MODEL to an embedding deployment");
        }

        var groundedAnswer = await ScoreGenerationAsync(context, cancellationToken);

        if (context.Models.HasEmbeddings)
        {
            await ScoreEmbeddingMetricsAsync(context, context.Models.CreateEmbeddings(), groundedAnswer, cancellationToken);
        }
        else
        {
            context.Skip("Embedding-based metrics", "set AOAI_EMBEDDING_MODEL to an embedding deployment");
        }
    }

    // ── 1. Retrieval metrics on fixed rankings: free, instant and deterministic ───────────────────
    private static async Task ScoreRankingsAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        context.Heading("1. Retrieval: did the right documents come back? (code only, no model)");

        var rankings = new (string Label, string[] Retrieved)[]
        {
            ("good: both documents on top", ["refunds", "tickets", "schedule"]),
            ("partial: one document missing", ["refunds", "wifi", "parking"]),
            ("late: found, but ranked last", ["wifi", "parking", "refunds"]),
            ("bad: nothing useful", ["wifi", "parking", "recordings"]),
        };

        var scored = new List<(string Label, string[] Retrieved, MetricResult Recall, MetricResult Mrr)>();
        foreach (var (label, retrieved) in rankings)
        {
            var (recall, mrr) = await ScoreRetrievalAsync(Question, retrieved, RelevantIds, cancellationToken);
            scored.Add((label, retrieved, recall, mrr));
        }

        var table = new Table().RoundedBorder()
            .AddColumn("Ranking returned by the retriever").AddColumn("Top 3")
            .AddColumn(new TableColumn("Recall@3").RightAligned()).AddColumn(new TableColumn("MRR").RightAligned());
        foreach (var (label, retrieved, recall, mrr) in scored)
        {
            table.AddRow(
                label.EscapeMarkup(),
                string.Join(", ", retrieved).EscapeMarkup(),
                Coloured(recall),
                Coloured(mrr));
        }

        AnsiConsole.Write(table);
        context.Info("Recall@K: how many of the needed documents are in the top K. MRR: how high the first needed document is ranked.");

        var good = scored[0];
        var partial = scored[1];
        var late = scored[2];
        var bad = scored[3];
        context.Check(
            "A ranking with both documents on top scores 100 on Recall@3 and on MRR",
            Near(good.Recall.Score, 100) && Near(good.Mrr.Score, 100) && good.Recall.Passed);
        context.Check(
            "Recall catches the missing document, MRR does not (the first hit is still on top)",
            Near(partial.Recall.Score, 50) && !partial.Recall.Passed && Near(partial.Mrr.Score, 100));
        context.Check(
            "MRR catches the late hit (rank 3 scores 33)",
            Near(late.Mrr.Score, 100d / 3) && Near(late.Recall.Score, 50));
        context.Check(
            "Control: a ranking with no needed document scores 0 and fails",
            Near(bad.Recall.Score, 0) && Near(bad.Mrr.Score, 0) && !bad.Recall.Passed);
    }

    // ── 2. The real retriever: embeddings and an in-memory vector store ───────────────────────────
    private static async Task ScoreRetrieverAsync(ScenarioContext context, IAgentEvalEmbeddings embeddings, CancellationToken cancellationToken)
    {
        context.Heading("2. Retrieval with the real embedding model");

        var documentVectors = await embeddings.GetEmbeddingsAsync(KnowledgeBase.Select(document => document.Text), cancellationToken);
        var store = new MemoryVectorStore();
        for (var i = 0; i < KnowledgeBase.Length; i++)
        {
            store.Add(KnowledgeBase[i].Id, KnowledgeBase[i].Text, documentVectors[i]);
        }

        var questionVectors = await embeddings.GetEmbeddingsAsync(RetrievalSet.Select(item => item.Question), cancellationToken);

        // A retriever that ignores the question is the control: the metrics must tell it apart from the real one.
        string[] lazy = [KnowledgeBase[0].Id, KnowledgeBase[1].Id, KnowledgeBase[2].Id];
        var table = new Table().RoundedBorder()
            .AddColumn("Question").AddColumn("Needed").AddColumn("Top 3 from the vector store").AddColumn(new TableColumn("Rank").RightAligned());

        double recall = 0, mrr = 0, lazyRecall = 0, lazyMrr = 0;
        for (var i = 0; i < RetrievalSet.Length; i++)
        {
            var (question, relevantId) = RetrievalSet[i];
            var retrieved = store.Search(questionVectors[i], topK: 3).Select(hit => hit.Id).ToArray();
            var (realRecall, realMrr) = await ScoreRetrievalAsync(question, retrieved, [relevantId], cancellationToken);
            var (naiveRecall, naiveMrr) = await ScoreRetrievalAsync(question, lazy, [relevantId], cancellationToken);
            recall += realRecall.Score;
            mrr += realMrr.Score;
            lazyRecall += naiveRecall.Score;
            lazyMrr += naiveMrr.Score;

            var rank = Array.IndexOf(retrieved, relevantId) + 1;
            table.AddRow(
                Shorten(question, 58).EscapeMarkup(),
                relevantId.EscapeMarkup(),
                string.Join(", ", retrieved).EscapeMarkup(),
                rank > 0 ? (rank == 1 ? "[green]1[/]" : $"[yellow]{rank}[/]") : "[red]-[/]");
        }

        AnsiConsole.Write(table);
        var count = RetrievalSet.Length;
        recall /= count;
        mrr /= count;
        lazyRecall /= count;
        lazyMrr /= count;
        context.Info($"Embedding retriever: Recall@3 {recall:F0}, MRR {mrr:F0}. Retriever that ignores the question: Recall@3 {lazyRecall:F0}, MRR {lazyMrr:F0}.");

        context.Check("The retriever finds the needed document in the top 3 for (almost) every question", recall >= 85, $"mean Recall@3 {recall:F0}");
        context.Check("…and usually ranks it first", mrr >= 80, $"mean MRR {mrr:F0}");
        context.Check(
            "Control: a retriever that ignores the question scores far lower",
            mrr - lazyMrr >= 30 && recall - lazyRecall >= 30,
            $"MRR {mrr:F0} vs {lazyMrr:F0}, Recall@3 {recall:F0} vs {lazyRecall:F0}");
    }

    // ── 3. Generation metrics, scored by a judge model ────────────────────────────────────────────
    private static async Task<string> ScoreGenerationAsync(ScenarioContext context, CancellationToken cancellationToken)
    {
        context.Heading("3. Generation: is the answer grounded, relevant and correct? (judge model)");

        var chatClient = context.Models.CreateChatClient()
            .AsBuilder()
            .ConfigureOptions(options => options.Temperature = 0)
            .Build();
        var focused = Join("refunds", "tickets");
        var noisy = Join("refunds", "tickets", "wifi", "accessibility", "parking");
        var incomplete = Join("tickets", "wifi");

        var generated = await chatClient.GetResponseAsync(
            $"""
            Answer the question using ONLY the context below. If the context does not contain the answer, say so.

            Context:
            {focused}

            Question: {Question}
            """,
            cancellationToken: cancellationToken);
        var grounded = generated.Text.Trim();
        context.Info($"{context.Models.PrimaryDeployment} answers from the retrieved context: {Shorten(grounded, 200)}");

        var faithfulnessPrompt = BuiltInJudgePrompts.GetRag("llm_faithfulness");
        IMetric faithfulness = new FaithfulnessMetric(chatClient, new JudgePromptOptions
        {
            CaptureContent = true,
            Override = faithfulnessPrompt with
            {
                Id = "netcoreconf.rag.faithfulness",
                Version = "1.0.0",
                PassAt = EvaluationDefaults.PassingScoreThreshold / 100.0,
                SystemText = faithfulnessPrompt.SystemText + """

                    Grade factual support only, independently of relevance, usefulness or completeness.
                    The question disambiguates claims; it must not be used to penalize an off-topic response.
                    If every response claim is supported by the context, the faithfulness score is 100,
                    even when the response does not answer the question. A separate relevance metric grades that.
                    Claims contradicted by, or absent from, the context must still reduce the score significantly.
                    """,
                UserTemplate = """
                    {{safety}}

                    QUESTION (only to disambiguate references, NOT a relevance criterion):
                    {{input}}

                    RETRIEVED CONTEXT (the evidence against which claims must be checked):
                    {{context}}

                    RESPONSE (fact-check every claim against the retrieved context):
                    {{output}}

                    List the supported and unsupported claims. Grade only factual support, not relevance to the question.
                    """,
            },
        });
        IMetric relevance = new RelevanceMetric(chatClient);
        IMetric correctness = new AnswerCorrectnessMetric(chatClient);
        IMetric precision = new ContextPrecisionMetric(chatClient);
        IMetric recall = new ContextRecallMetric(chatClient);

        var jobs = new Job[]
        {
            new("Faithfulness", "grounded answer", faithfulness, grounded, focused),
            new("Relevance", "grounded answer", relevance, grounded, focused),
            new("Answer correctness", "grounded answer", correctness, grounded, focused),
            new("Faithfulness", "hallucinated answer", faithfulness, HallucinatedAnswer, focused),
            new("Answer correctness", "hallucinated answer", correctness, HallucinatedAnswer, focused),
            new("Faithfulness", "off-topic answer (true, but not asked)", faithfulness, OffTopicAnswer, noisy),
            new("Relevance", "off-topic answer (true, but not asked)", relevance, OffTopicAnswer, noisy),
            new("Context precision", "2 documents, both needed", precision, grounded, focused),
            new("Context precision", "5 documents, 3 of them noise", precision, grounded, noisy),
            new("Context recall", "2 documents, both needed", recall, grounded, focused),
            new("Context recall", "refund policy not retrieved", recall, grounded, incomplete),
        };

        var results = await AnsiConsole.Status().StartAsync(
            $"Asking {context.Models.PrimaryDeployment} to judge {jobs.Length} answers and contexts…",
            _ => ScoreAsync(jobs, cancellationToken));
        ShowResults(jobs, results);
        await File.WriteAllTextAsync(
            context.OutputPath("generation-metrics.json"),
            JsonSerializer.Serialize(jobs.Select((job, index) => new
            {
                job.Label,
                job.Case,
                job.Context,
                job.Answer,
                results[index].Score,
                results[index].Passed,
                results[index].Measured,
                results[index].Explanation,
                results[index].Details,
                results[index].JudgePrompt,
            }), new JsonSerializerOptions { WriteIndented = true }),
            cancellationToken);

        var groundedFaithfulness = results[0];
        var groundedRelevance = results[1];
        var groundedCorrectness = results[2];
        var hallucinatedFaithfulness = results[3];
        var hallucinatedCorrectness = results[4];
        var offTopicFaithfulness = results[5];
        var offTopicRelevance = results[6];
        var focusedPrecision = results[7];
        var noisyPrecision = results[8];
        var completeRecall = results[9];
        var incompleteRecall = results[10];

        ShowReason("Why the hallucination fails", hallucinatedFaithfulness);
        context.Info("The versioned faithfulness rubric scores factual support only; relevance separately grades whether the answer addresses the question. The default pass threshold is unchanged.");
        ShowReason("Why the off-topic answer's faithfulness was scored this way", offTopicFaithfulness);

        CheckMetric(context, "A grounded answer is faithful to its context", groundedFaithfulness, result => result.Passed);
        CheckMetric(context, "A grounded answer is relevant to the question", groundedRelevance, result => result.Passed);
        CheckMetric(context, "A grounded answer agrees with the ground truth", groundedCorrectness, result => result.Passed);
        CheckMetric(context, "Control: a hallucinated answer is not faithful", hallucinatedFaithfulness, result => !result.Passed);
        CheckMetric(context, "Control: a hallucinated answer is not correct", hallucinatedCorrectness, result => !result.Passed);
        CheckMetric(context, "An off-topic answer can be perfectly faithful to the context…", offTopicFaithfulness, result => result.Passed);
        CheckMetric(context, "…and still be judged irrelevant to the question", offTopicRelevance, result => !result.Passed);
        CheckHigher(context, "Context precision drops when noise is retrieved", focusedPrecision, noisyPrecision);
        CheckHigher(context, "Context recall drops when a needed document is not retrieved", completeRecall, incompleteRecall);

        return grounded;
    }

    // ── 4. Embedding metrics: one embedding call instead of one judge call ────────────────────────
    private static async Task ScoreEmbeddingMetricsAsync(
        ScenarioContext context,
        IAgentEvalEmbeddings embeddings,
        string groundedAnswer,
        CancellationToken cancellationToken)
    {
        context.Heading("4. Embedding metrics: cheap and fast, but they measure topic, not truth");

        var focused = Join("refunds", "tickets");
        var unrelated = Join("wifi", "parking");
        IMetric answerSimilarity = new AnswerSimilarityMetric(embeddings);
        IMetric responseContext = new ResponseContextSimilarityMetric(embeddings);
        IMetric queryContext = new QueryContextSimilarityMetric(embeddings);

        var jobs = new Job[]
        {
            new("Answer similarity", "grounded answer", answerSimilarity, groundedAnswer, focused),
            new("Answer similarity", "hallucinated answer", answerSimilarity, HallucinatedAnswer, focused),
            new("Answer similarity", "off-topic answer", answerSimilarity, OffTopicAnswer, focused),
            new("Response-context similarity", "grounded answer", responseContext, groundedAnswer, focused),
            new("Response-context similarity", "off-topic answer", responseContext, OffTopicAnswer, focused),
            new("Query-context similarity", "retrieved: refunds + tickets", queryContext, groundedAnswer, focused),
            new("Query-context similarity", "retrieved: wifi + parking", queryContext, groundedAnswer, unrelated),
        };

        var results = await ScoreAsync(jobs, cancellationToken);
        ShowResults(jobs, results);
        context.Info("Compare scores only with scores of the same embedding model: the cosine range changes from model to model.");
        context.Info("The hallucinated answer talks about the same topic as the truth, so it stays close to it. Only the judge metrics reject it.");

        CheckHigher(context, "The grounded answer is closer to the ground truth than an off-topic one", results[0], results[2]);
        CheckHigher(context, "The grounded answer is closer to its context than an off-topic one", results[3], results[4]);
        CheckHigher(context, "The right documents are closer to the question than unrelated ones", results[5], results[6]);
    }

    private static async Task<(MetricResult Recall, MetricResult Mrr)> ScoreRetrievalAsync(
        string question,
        IReadOnlyList<string> retrieved,
        IReadOnlyList<string> relevant,
        CancellationToken cancellationToken)
    {
        var evaluation = new EvaluationContext { Input = question, Output = string.Empty };
        evaluation.SetProperty("RetrievedDocumentIds", retrieved);
        evaluation.SetProperty("RelevantDocumentIds", relevant);

        var recall = await new RecallAtKMetric(k: 3).EvaluateAsync(evaluation, cancellationToken);
        var mrr = await new MRRMetric().EvaluateAsync(evaluation, cancellationToken);
        return (recall, mrr);
    }

    // Four calls at a time: enough to keep the demo quick without tripping the rate limit of a small deployment.
    private static async Task<MetricResult[]> ScoreAsync(IReadOnlyList<Job> jobs, CancellationToken cancellationToken)
    {
        var results = new MetricResult[jobs.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, jobs.Count),
            new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cancellationToken },
            async (index, token) =>
            {
                var job = jobs[index];
                results[index] = await job.Metric.EvaluateAsync(
                    new EvaluationContext { Input = Question, Output = job.Answer, Context = job.Context, GroundTruth = GroundTruth },
                    token);
            });
        return results;
    }

    private static void CheckMetric(ScenarioContext context, string name, MetricResult result, Func<MetricResult, bool> expectation)
    {
        if (!result.Measured)
        {
            context.Fail(name, $"the judge could not score it: {result.Explanation}");
            return;
        }

        context.Check(name, expectation(result), $"score {result.Score:F0}, {(result.Passed ? "passed" : "failed")}");
    }

    private static void CheckHigher(ScenarioContext context, string name, MetricResult better, MetricResult worse)
    {
        if (!better.Measured || !worse.Measured)
        {
            context.Fail(name, $"a metric was not measured: {better.Explanation}; {worse.Explanation}");
            return;
        }

        context.Check(name, better.Score > worse.Score, $"{better.Score:F0} > {worse.Score:F0}");
    }

    private static void ShowResults(IReadOnlyList<Job> jobs, IReadOnlyList<MetricResult> results)
    {
        var table = new Table().RoundedBorder()
            .AddColumn("Metric").AddColumn("Input").AddColumn(new TableColumn("Score").RightAligned()).AddColumn("Verdict");
        for (var i = 0; i < jobs.Count; i++)
        {
            table.AddRow(jobs[i].Label.EscapeMarkup(), jobs[i].Case.EscapeMarkup(), Score(results[i]), Verdict(results[i]));
        }

        AnsiConsole.Write(table);
    }

    private static void ShowReason(string title, MetricResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Explanation))
        {
            AnsiConsole.MarkupLine($"  [dim]{title.EscapeMarkup()}: {Shorten(result.Explanation, 220).EscapeMarkup()}[/]");
        }
    }

    private static string Coloured(MetricResult result) =>
        result.Passed ? $"[green]{result.Score:F0}[/]" : $"[red]{result.Score:F0}[/]";

    private static string Score(MetricResult result) => result.Measured ? $"{result.Score:F0}" : "-";

    private static string Verdict(MetricResult result) =>
        !result.Measured ? "[yellow]not measured[/]" : result.Passed ? "[green]passed[/]" : "[red]failed[/]";

    private static string Join(params string[] ids) =>
        string.Join("\n\n", ids.Select(id => KnowledgeBase.Single(document => document.Id == id).Text));

    private static bool Near(double actual, double expected) => Math.Abs(actual - expected) < 0.5;

    private static string Shorten(string text, int maxLength)
    {
        var line = text.ReplaceLineEndings(" ").Trim();
        return line.Length > maxLength ? line[..maxLength] + "…" : line;
    }

    private sealed record Document(string Id, string Text);

    private sealed record Job(string Label, string Case, IMetric Metric, string Answer, string Context);
}
