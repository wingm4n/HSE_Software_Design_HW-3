using System.Globalization;
using System.Net;
using VyshBuild.Contracts;
using VyshBuild.Shared;

namespace VyshBuild.Gateway;

internal static class Pages
{
    public static IResult Dashboard(AssignmentAnalyticsDto analytics)
    {
        string assignment = Encode(analytics.AssignmentId);
        string reportRows = string.Concat(analytics.Reports.Select(report => $"""
            <tr><td>{Encode(report.StudentName)}</td><td>#{report.AttemptNumber}</td><td>{Badge(report.IsSuccess)}</td>
            <td>{Encode(report.DetectedLanguage)}</td><td><a href="/ui/reports/{report.Id}">Открыть →</a></td></tr>
            """));
        string table = analytics.Reports.Count == 0
            ? "<p class=muted>Отчётов пока нет. Загрузите первую работу, чтобы увидеть результат.</p>"
            : $"""<div class="scroll"><table><thead><tr><th>Студент</th><th>Попытка</th><th>Статус</th><th>Язык</th><th>Карточка</th></tr></thead><tbody>{reportRows}</tbody></table></div>""";
        string modeLinks = string.Join("", new[] { ("all", "Все"), ("latest", "Последние"), ("best", "Лучшие") }
            .Select(item => $"""<a href="?mode={item.Item1}" class="{(item.Item1 == analytics.Mode ? "active" : "")}">{item.Item2}</a>"""));
        string percent = analytics.PassRatePercent.ToString("0.##", CultureInfo.GetCultureInfo("ru-RU"));
        return Page($"Задание {assignment}", $"""
            <p class="eyebrow">ПАНЕЛЬ ПРЕПОДАВАТЕЛЯ</p>
            <h1>Задание {assignment}</h1>
            <div class="metrics">
              <div><strong>{analytics.TotalSubmissions}</strong>Отчётов</div>
              <div><strong>{analytics.GreenCount}</strong>Зелёных</div>
              <div><strong>{analytics.RedCount}</strong>Красных</div>
              <div><strong>{percent}%</strong>Прошли проверку</div>
            </div>
            <section><h2>Загрузить работу</h2>
              <form action="/ui/submissions" method="post" enctype="multipart/form-data">
                <input type="hidden" name="assignmentId" value="{assignment}">
                <label>Имя студента<input name="studentName" placeholder="Имя Фамилия" required maxlength="200"></label>
                <label>Файл<input name="file" type="file" accept=".zip,.cs,.py,.cpp" required></label>
                <button>Отправить на проверку</button>
              </form>
              <p class="muted">ZIP, C#, Python или C++. Эвристика не запускает исходный код.</p>
            </section>
            <section>
              <div class="toolbar"><h2>Результаты</h2><nav aria-label="Режим отчётов">{modeLinks}</nav></div>
              {table}
            </section>
            """);
    }

    public static IResult Report(BuildReportDto report)
    {
        string checks = string.Concat(report.Checks.Select(check =>
        {
            string state = check.Passed ? "ok" : check.Message.StartsWith("Warning:", StringComparison.Ordinal) ? "warn" : "fail";
            return $"<tr><td><code>{Encode(check.RuleName)}</code></td><td><span class='badge {state}'>{state.ToUpperInvariant()}</span></td><td>{Encode(check.Message)}</td></tr>";
        }));
        return Page("Карточка билда", $"""
            <p><a href="/ui/assignments/{Encode(Uri.EscapeDataString(report.AssignmentId))}">← К заданию {Encode(report.AssignmentId)}</a></p>
            <p class="eyebrow">ОТЧЁТ О ПРОВЕРКЕ</p>
            <div class="toolbar"><h1>Карточка билда</h1>{Badge(report.IsSuccess)}</div>
            <p class="lead">{Encode(report.Summary)}</p>
            <p class="muted">{Encode(report.StudentName)} · Попытка #{report.AttemptNumber} · {Encode(report.DetectedLanguage)} · {report.AnalyzedAt:yyyy-MM-dd HH:mm} UTC</p>
            <p><a href="/api/v1/submissions/{report.SubmissionId}/file">Скачать артефакт</a> · <a href="/api/v1/reports/{report.Id}">Отчёт JSON</a></p>
            <section><h2>Правила</h2><div class="scroll"><table><thead><tr><th>Проверка</th><th>Статус</th><th>Комментарий</th></tr></thead><tbody>{checks}</tbody></table></div></section>
            <section><h2>Лог проверки</h2><pre>{Encode(report.BuildLog)}</pre></section>
            """);
    }

    public static IResult Error(ApiException error)
    {
        string recovery = error.SubmissionId is Guid id
            ? $"<p>Сдача сохранена: <code>{id}</code></p><form method='post' action='/ui/submissions/{id}/reanalyze'><button>Повторить анализ</button></form>"
            : "";
        return Page("Не удалось выполнить запрос", $"""
            <p class="eyebrow">ОШИБКА · HTTP {error.Status}</p>
            <h1>Не удалось выполнить запрос</h1>
            <section class="error"><h2>{Encode(error.Title)}</h2><p>{Encode(error.Message)}</p>{recovery}</section>
            <p><a href="/">На главную</a></p>
            """, error.Status);
    }

    private static string Badge(bool green) => green
        ? "<span class='badge ok'>GREEN · Passed</span>"
        : "<span class='badge fail'>RED · Failed</span>";

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static IResult Page(string title, string body, int status = 200) => Results.Content($$"""
        <!doctype html>
        <html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <title>{{title}} | ВышBuild</title>
        <style>
        :root {color-scheme:light; --ink:#162338; --muted:#52627a; --line:#dce4ef; --blue:#184dba}
        * {box-sizing:border-box} body {margin:0;background:#f3f6fb;color:var(--ink);font:16px/1.55 system-ui,sans-serif}
        header {background:#10203a;color:#fff} header div,main,footer {max-width:1040px;margin:auto;padding:16px 24px}
        header div,.toolbar {display:flex;justify-content:space-between;align-items:center;gap:14px;flex-wrap:wrap}
        header a {color:#fff} .brand {font-weight:850;text-decoration:none;letter-spacing:.02em;font-size:1.2rem}
        main {padding-top:34px} h1,h2,p {overflow-wrap:anywhere} h1 {margin:0;font-size:clamp(2rem,6vw,3.1rem);line-height:1.1}
        h2 {margin:0 0 12px;font-size:1.23rem} .toolbar h2 {margin:0} .lead {font-size:1.12rem}
        .eyebrow {color:var(--blue);font-size:.76rem;font-weight:800;letter-spacing:.12em;margin:10px 0}
        .muted,footer {color:var(--muted);font-size:.9rem} a {color:var(--blue)}
        section,.metrics>div {background:#fff;border:1px solid var(--line);border-radius:14px;padding:20px}
        section {margin-top:18px} .metrics {display:grid;grid-template-columns:repeat(auto-fit,minmax(145px,1fr));gap:12px;margin:22px 0 0}
        .metrics strong {display:block;font-size:1.8rem;line-height:1.15} .metrics div {color:var(--muted)}
        form {display:flex;gap:12px;align-items:end;flex-wrap:wrap} label {font-size:.88rem;font-weight:650;max-width:100%}
        input,button {font:inherit;border:1px solid var(--line);border-radius:8px;padding:8px 10px} input {display:block;max-width:100%}
        button {background:var(--blue);color:white;cursor:pointer;font-weight:700} nav {display:flex;gap:4px;flex-wrap:wrap}
        nav a {text-decoration:none;padding:5px 10px;border-radius:8px} nav .active {background:#e6eeff;font-weight:750}
        .scroll {overflow-x:auto} table {width:100%;border-collapse:collapse;text-align:left;margin-top:10px}
        th,td {padding:10px;border-bottom:1px solid var(--line)} th {font-size:.85rem;color:var(--muted)}
        .badge {display:inline-block;width:max-content;border-radius:999px;padding:4px 10px;font-size:.76rem;font-weight:800}
        .ok {background:#dcfce7;color:#14532d} .fail {background:#fee2e2;color:#991b1b} .warn {background:#fef3c7;color:#78350f}
        .error {border-left:5px solid #b91c1c} pre {white-space:pre-wrap;overflow-wrap:anywhere;background:#10203a;color:#e5edfd;border-radius:8px;padding:16px;margin:0}
        </style></head><body>
        <header><div><a class="brand" href="/">ВышBuild</a><a href="/swagger">Swagger API ↗</a></div></header>
        <main>{{body}}</main><footer>Учебная проверка исходников · Если зелёное — можно спать</footer>
        </body></html>
        """, "text/html; charset=utf-8", statusCode: status);
}
