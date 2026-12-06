# AI integration setup

One AI feature exists: **starter code** for code questions. An instructor asks for a skeleton (function signature, input
reading, comments) in one of the question's languages; the API returns it and saves nothing. The instructor reviews it and
puts it in the question's `starterCode` if they want. It never writes a solution on purpose (the system prompt forbids it),
but the instructor must still check it before students see it.

Endpoints (Instructor, own questions only): `GET /api/ai/status`, `POST /api/questions/{id}/starter-code` with
`{ "language": "python" }` (10 per minute per IP).

**Status of this integration:** the provider code uses the official Anthropic C# SDK (`Anthropic` NuGet package 13.9.0).
Tests cover the disabled path, the request validation and the parsing of the reply. It has **not** been called with a real
API key in this project, so treat it as unverified until the check below passes.

## Disabled by default

`Ai:Provider` is `Disabled`. Then `GET /api/ai/status` answers `{ starterCode: { enabled: false, provider: "Disabled" } }`
and the generate endpoint answers `503 ai_not_configured`. No placeholder text is ever returned.

## Enable with Anthropic

You need an API key from the Anthropic Console. Never put it in appsettings.json or in git.

```powershell
cd "D:\Grad Project\Examora\Backend\src\ExamProctoring.Api"
dotnet user-secrets set "Ai:Provider" "Anthropic"
dotnet user-secrets set "Ai:Anthropic:ApiKey" "<your key>"
```

Production: environment variables `Ai__Provider=Anthropic` and `Ai__Anthropic__ApiKey=<key>`. The API refuses to start when
the provider is Anthropic and no key is set.

| Key | Default | Meaning |
|---|---|---|
| `Ai:Provider` | `Disabled` | `Anthropic` to enable. |
| `Ai:Anthropic:ApiKey` | | Secret. |
| `Ai:Anthropic:Model` | `claude-opus-5-5` | Model id. |
| `Ai:Anthropic:MaxTokens` | 8000 | Upper bound of the reply. |
| `Ai:Anthropic:TimeoutSeconds` | 120 | Per request. |

What is sent: the question text and the language, nothing else. Tests, model answers, student data and identity data are
never sent. The question text is passed as data, and the system prompt tells the model to ignore instructions inside it. The key is never logged. If the provider
fails or refuses, the endpoint answers `502 ai_failed` and the failure is logged without the key.

Cost: every generate call is a paid API request. The rate limit (10/min per IP) bounds accidental loops; there is no other
budget control.

## Check it works

1. `GET /api/ai/status` (Instructor) → `enabled: true, provider: "Anthropic"`.
2. `POST /api/questions/{codeQuestionId}/starter-code` with `{ "language": "python" }` → `200` with `starterCode` that is a
   skeleton, not a solution.
3. With a wrong key → `502 ai_failed` (and an error in the API log).
