# Dapr Workflow Concerto

A Dapr Workflow demo that orchestrates music playback across two .NET services with real-time P5.js visualization. The stack — both services, their Dapr sidecars, and a Valkey state store — runs together under .NET Aspire. The `ConcertoWorkflow.App` service drives the orchestration, while `NoteStreamApp` streams notes to the browser via Server-Sent Events (SSE), where a P5.js canvas visualizes the music and Web MIDI or Web Audio handles playback.

## Architecture

```mermaid
flowchart LR
    FE[Front-end] --HTTP--> CWA[ConcertoWorkflow.App]
    CWA --Dapr invoke--> DAPR_CWA[Dapr sidecar
    ConcertoWorkflow.App]
    DAPR_CWA --Dapr invoke--> DAPR_NSA[Dapr sidecar
    NoteStreamApp]
    DAPR_NSA --Dapr invoke--> NSA[NoteStreamApp]
    NSA --SSE--> FE
    CWA <--workflow state--> DAPR_CWA
    DAPR_CWA <--workflow state--> VK[(Valkey)]
    DD[Dapr Dev Dashboard] -.reads.-> VK
    FE --WebMIDI--> HI[Audio/MIDI Interface]
    HI --MIDI--> HS[Synthesizer]
```

| Component | Description |
|---|---|
| **Front-end** | P5.js canvas served from NoteStreamApp. Connects to SSE for real-time note events and sends HTTP requests to start/control the workflow. |
| **ConcertoWorkflow.AppHost** | .NET Aspire entry point. Wires up Valkey and both service projects with their Dapr sidecars, and supplies the Dapr components from its `Resources/` folder. |
| **ConcertoWorkflow.ServiceDefaults** | Aspire-shared OpenTelemetry, health checks, resilience, and service discovery. Referenced by both service projects. |
| **ConcertoWorkflow.App** (`music-app`, port 5500) | Dapr Workflow orchestration service. `MusicWorkflow` loops through music scores and invokes activities to send notes. |
| **NoteStreamApp** (`note-stream-app`, port 5051) | Receives notes via Dapr service invocation, queues them as SSE events, and serves the front-end static files. |
| **Dapr sidecars** | One sidecar per service (managed by Aspire). Handle service-to-service invocation between `music-app` and `note-stream-app`, and back the Dapr Workflow runtime in `music-app` with Valkey as the state store. |
| **Valkey** (port 16379) | Workflow state store, used by the `music-app` Dapr sidecar to persist workflow execution history. Configured by the `workflow-store` component in `ConcertoWorkflow.AppHost/Resources/statestore.yaml`. |
| **Dapr Dev Dashboard** (port 9090) | Local dev dashboard binary. Reads from the same state store to inspect running and completed workflow instances. Started separately, not by `aspire run`. |
| **Audio/MIDI Interface** | Optional hardware interface that routes MIDI messages from the browser to an external synthesizer. |
| **Synthesizer** | External hardware synth that produces sound when using Web MIDI playback. |

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (the `global.json` pins 10.0.400 or a later 10.0 patch)
- [Aspire CLI](https://aspire.dev/get-started/install-cli/) 13.6.5 (see below). The demo uses Aspire 13.x packages, so don't install the 17.x CLI.
- [Docker](https://www.docker.com/) or [Podman](https://podman.io/docs/installation)
- [Dapr CLI](https://docs.dapr.io/getting-started/install-dapr-cli/) 1.19 with Dapr runtime 1.19.2 (see below)
- [Diagrid Dapr Dev Dashboard](https://docs.diagrid.io/develop/local-development/dev-dashboard/) (optional, to inspect workflow instances)
- A modern browser (Chrome or Edge recommended for Web MIDI support)
- Optional: a hardware MIDI synthesizer connected via an audio/MIDI interface

### Dapr runtime 1.19.2

If you have an older Dapr runtime initialized (for example 1.16 from an earlier demo), remove it first:

```bash
dapr uninstall
dapr init --runtime-version 1.19.2
dapr --version
```

`dapr --version` must show `Runtime version: 1.19.2`.

### Aspire CLI 13.6.5

Install exactly this version (macOS and Linux):

```bash
curl -fsSL https://aka.ms/aspire/get/install.sh | bash -s -- --version 13.6.5
```

On Windows (PowerShell):

```powershell
iex "& { $(irm https://aka.ms/aspire/get/install.ps1) } -Version 13.6.5"
```

Check it with `aspire --version`, which must show `13.6.5`. If you already have a newer Aspire CLI, run the command above again to replace it.

## Running the project

From the repository root:

```bash
cd ConcertoWorkflowSolution
aspire run
```

The Aspire dashboard opens automatically in your browser. From the resource list:

- Open the `note-stream-app` HTTP endpoint (or [http://localhost:5051](http://localhost:5051)) to load the P5.js frontend.
- Use the `music-app` HTTP endpoint ([http://localhost:5500](http://localhost:5500)) to call workflow APIs directly.

## Tests

Unit tests for the workflow and its activities (no Dapr needed):

```bash
dotnet test --project ConcertoWorkflowSolution/ConcertoWorkflow.Tests
```

The smoke test starts the whole AppHost and runs through the endpoints below. It needs Docker and the Dapr runtime from above, and uses the fixed ports 5500, 5051 and 16379, so stop `aspire run` first:

```bash
dotnet test --project ConcertoWorkflowSolution/ConcertoWorkflow.SmokeTests
```

CI runs the unit tests, this smoke test and an `aspire run` check on every pull request and every Monday.

## Endpoints

All workflow endpoints live on `http://localhost:5500`. The full request set with examples is in [`ConcertoWorkflowSolution/ConcertoWorkflow.App/ConcertoWorkflow.App.http`](ConcertoWorkflowSolution/ConcertoWorkflow.App/ConcertoWorkflow.App.http) — open it in VS Code (REST Client extension) or JetBrains Rider/IntelliJ to fire requests interactively.

Quick examples with curl:

```bash
# Start a workflow
curl -X POST http://localhost:5500/startmusic \
  -H "Content-Type: application/json" \
  -d '{
        "title":"Demo",
        "bpm":120,
        "repeats":1,
        "notes":[{"id":"n1","noteName":"C4","type":"note","noteLength":"1/4","interval":"1/4"}]
      }'

# Get status (replace <id> with the instanceId from the start response)
curl http://localhost:5500/musicstatus/<id>

# Pause / resume / terminate
curl -X POST http://localhost:5500/pause/<id>
curl -X POST http://localhost:5500/resume/<id>
curl -X POST http://localhost:5500/terminate/<id>

# Approve event (raises an "approve" event in the workflow)
curl -X POST http://localhost:5500/approve/<id>/true
```

## Inspect the workflows with the Dapr Dev Dashboard

The [Dapr Dev Dashboard](https://github.com/diagridio/dev-dashboard) is a local dev tool that shows the Dapr apps running on your machine. Look at the `MusicWorkflow` you just started, its `MeasureLatencyActivity` and `SendNoteActivity` calls and their inputs and outputs.

Install it on macOS or Linux:

```sh
curl -sSL https://raw.githubusercontent.com/diagridio/dev-dashboard/main/scripts/install.sh | sh
```

Or on Windows (PowerShell):

```powershell
iwr -useb https://raw.githubusercontent.com/diagridio/dev-dashboard/main/scripts/install.ps1 | iex
```

Start it while the demo is running:

```sh
diagrid-dev-dashboard
```

It opens your browser at `http://localhost:9090`.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/diagridio/dev-dashboard/main/docs/images/workflow-overview-dark.png">
  <img alt="Dapr Dev Dashboard: workflow overview" src="https://raw.githubusercontent.com/diagridio/dev-dashboard/main/docs/images/workflow-overview-light.png">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="https://raw.githubusercontent.com/diagridio/dev-dashboard/main/docs/images/workflow-detail-dark.png">
  <img alt="Dapr Dev Dashboard: workflow detail" src="https://raw.githubusercontent.com/diagridio/dev-dashboard/main/docs/images/workflow-detail-light.png">
</picture>


## Audio playback: Web MIDI vs Web Audio

The front-end supports two playback modes, selectable via the **Playback Type** dropdown at the top of the page. If a MIDI device is detected the type is set to **midi** by default. If no MIDI device is detected the type is set to **audio**.

### Web MIDI

Sends MIDI messages to a hardware synthesizer connected through an audio/MIDI interface. Select the target MIDI device in the dropdown. This requires:

- A browser that supports the Web MIDI API (Chrome/Edge).
- A MIDI-capable synthesizer connected to your machine.

### Web Audio

Uses the browser's built-in Web Audio API with oscillator-based synthesis — no external hardware needed.

## Learn more

- Learn Dapr with [Dapr University](https://www.diagrid.io/dapr-university).
- Join the [Dapr Discord](http://diagrid.ws/dapr-discord)!
- [Try Diagrid](https://www.diagrid.io/catalyst) to run & operate your workflows.
