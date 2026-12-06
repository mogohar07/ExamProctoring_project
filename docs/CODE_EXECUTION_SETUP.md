# Code execution setup

Student code never runs on the API server. The API sends it to a separate code-execution service and only reads back the
output. The only supported service is a self-hosted [Judge0 CE](https://github.com/judge0/judge0), which runs every program
in an `isolate` sandbox with CPU, memory, output and network limits.

Until a service is configured, `CodeExecution:Provider` is `Disabled` (the default):

- `GET /api/code-execution/status` answers `{ enabled: false, provider: "Disabled" }`.
- "Run" (`POST /api/attempts/{id}/answers/{questionId}/run`, `POST /api/questions/{id}/run`) answers `503 code_execution_unavailable`.
- Submitted code answers are marked `Manual` and the instructor grades them by hand. Nothing is faked.

**Status of this integration:** the API side (HTTP client, status mapping, output comparison, scoring, background grading)
is covered by tests with a stand-in runner. It has **not** been run against a real Judge0 server in this project yet. Do
the check at the end of this page before relying on it.

## 1. Run Judge0 (on a separate Linux machine or VM)

Judge0 needs Docker with privileged containers. Run it on a Linux host or VM that is not the API machine. Judge0 1.13 also
needs cgroup v1 on the host; Docker Desktop on Windows (WSL2) uses cgroup v2 and is not a good place for it. Check Judge0's
README for your OS.

```bash
# On the Judge0 host
wget https://github.com/judge0/judge0/releases/download/v1.13.1/judge0-v1.13.1.zip
unzip judge0-v1.13.1.zip && cd judge0-v1.13.1
# Edit judge0.conf:
#   REDIS_PASSWORD=<random>       POSTGRES_PASSWORD=<random>
#   AUTHN_HEADER=X-Auth-Token     AUTHN_TOKEN=<long random token>   (the API sends this header)
#   ENABLE_NETWORK=false          (programs get no network; keep it off)
#   MAX_CPU_TIME_LIMIT=20         MAX_WALL_TIME_LIMIT=41
#     (a code question may set up to 20 s; the API sends wall time = 2 x CPU + 1. With Judge0's lower defaults, keep
#      question time limits at 7 s or less, otherwise Judge0 rejects the run and the answer goes to manual grading.)
docker compose up -d db redis
sleep 10
docker compose up -d
curl -s http://localhost:2358/about
```

Do not expose port 2358 to the internet. Put the API and Judge0 on a private network, or behind a firewall rule that only
allows the API machine.

## 2. Configure the API

Configuration keys (appsettings, user secrets, or environment variables with `__`):

| Key | Default | Meaning |
|---|---|---|
| `CodeExecution:Provider` | `Disabled` | `Judge0` to enable. |
| `CodeExecution:Judge0:BaseUrl` | | For example `http://10.0.0.5:2358`. Required when the provider is Judge0 (the API refuses to start without it). |
| `CodeExecution:Judge0:AuthHeader` | `X-Auth-Token` | Same as Judge0's `AUTHN_HEADER`. |
| `CodeExecution:Judge0:AuthToken` | | Same as `AUTHN_TOKEN`. A secret: user secrets or environment only, never appsettings.json. |
| `CodeExecution:Judge0:LanguageIds` | c 50, cpp 54, java 62, python 71, javascript 63 | Judge0 CE 1.13 ids. Check `GET /languages` on your server. |
| `CodeExecution:Judge0:RequestTimeoutSeconds` | 60 | Per HTTP call. |
| `CodeExecution:MemoryLimitKb` | 262144 | Per run. |
| `CodeExecution:MaxOutputKb` | 64 | Output larger than this fails the test. |
| `CodeExecution:GradingBatchSize` | 20 | Answers graded per background pass (every 15 s). |

Development (Windows):

```powershell
cd "D:\Grad Project\Examora\Backend\src\ExamProctoring.Api"
dotnet user-secrets set "CodeExecution:Provider" "Judge0"
dotnet user-secrets set "CodeExecution:Judge0:BaseUrl" "http://<judge0-host>:2358"
dotnet user-secrets set "CodeExecution:Judge0:AuthToken" "<the AUTHN_TOKEN>"
```

Production: environment variables `CodeExecution__Provider`, `CodeExecution__Judge0__BaseUrl`,
`CodeExecution__Judge0__AuthToken`.

## 3. How it is used

- **Students** (website only, 20 runs/min): run their code against the question's **visible** tests. Hidden tests are never
  run or shown for them.
- **Instructors** (20 runs/min): run any code against **all** tests of their own question.
- **Grading**: after submit, each code answer is `Queued`; a background worker runs it against every test (hidden ones too)
  and scores `marks x passed weight / total weight` (2 decimals). Output is compared after removing trailing spaces at the
  end of each line and trailing blank lines. A compile error fails every test. If Judge0 cannot be reached or reports an
  internal error, the answer becomes `Failed` and the instructor grades it (and gets a `grading_needed` notification).
  The instructor can always override the score.

## 4. Check it works

1. `GET /api/code-execution/status` with any token → `{ "enabled": true, "provider": "Judge0", ... }`.
2. As the instructor of a code question with a test `1 2` → `3`:
   `POST /api/questions/{id}/run` with `{ "language": "python", "code": "print(sum(map(int, input().split())))" }` →
   `passed` equals `total`.
3. Same with `"code": "while True: pass"` → the test's `outcome` is `TimeLimitExceeded`.
4. Same with `"code": "import urllib.request; urllib.request.urlopen('http://example.com')"` → fails (no network).
