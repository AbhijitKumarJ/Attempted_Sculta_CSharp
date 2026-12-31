# Blog: teaching an agent to check its own prints

*December 2026 · Captured on Sculta.Net 0.4.7 (current release: 0.6.0, MIT)*

The interesting thing about a command-line modeler is not that a human can run
it. It is that an agent can run it, read the result, and decide what to do
next. `sculta-print --mcp` is a small, deliberately boring server that makes
that loop possible: four tools, newline-delimited JSON-RPC, and an inline PNG
when you ask for a heatmap.

This is a real session against the 0.4.7 binary.

## Start the server

```bash
sculta-print --mcp
```

It reads one JSON object per line from stdin and writes one JSON object per
line to stdout. No HTTP, no ports, no session handshake beyond the standard
MCP `initialize`. If you are wiring it into an agent, point the agent's stdio
MCP client at that command.

The `initialize` exchange is short:

```json
{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}
```

```json
{"jsonrpc":"2.0","id":1,"result":{"protocolVersion":"2024-11-05","capabilities":{"tools":{}},"serverInfo":{"name":"sculta-print","version":"0.4.7"}}}
```

Then ask what it can do:

```json
{"jsonrpc":"2.0","id":2,"method":"tools/list"}
```

The result is exactly four tools: `print_check`, `print_prep`, `print_export`,
and `print_profiles`. The whole schema is stored as compact single-line JSON,
about 1,515 characters and roughly 361 tokens by the acceptance estimator.
That matters when the schema lives in an agent's context window next to the
conversation: a print tool should not cost more context than the part it is
checking.

## Ask for a check

The simplest useful call is a check with a heatmap:

```json
{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"print_check","arguments":{"script":"bracket = box(0.060, 0.040, 0.012, z0=0) | bevel(vertical, 0.004, segs=2) | cut(cyl(0.005, 0.030, segs=20))","printer":"bambu_p1s","heatmap":"heat.png"}}}
```

The response has two content blocks. The first is the same DFM JSON the CLI
prints, containing `printable`, all nine check statuses, the stats, and any
issues. The second is an image block with the heatmap PNG as base64:

```json
{
  "jsonrpc": "2.0",
  "id": 3,
  "result": {
    "content": [
      {
        "type": "text",
        "text": "{\"ok\":true,\"printable\":true,\"printer\":\"bambu_p1s\",...}"
      },
      {
        "type": "image",
        "data": "iVBORw0KGgoAAAANSUhEUg...",
        "mimeType": "image/png"
      }
    ],
    "isError": false
  }
}
```

The text block is intentionally JSON rather than prose: an agent can parse
`printable`, branch on `checks.wall_thickness`, or read `stats.min_wall_mm`
without a second tool call. The image block is there for the human watching
the transcript. A client that supports MCP images renders it inline; one that
does not can still use the text.

## Let the server orient and export

`print_prep` combines the interesting steps: auto-orient, audit, optionally
export, and optionally write a heatmap. This is the call an agent should reach
for when the question is "make this printable" rather than "tell me whether it
is printable."

```json
{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"print_prep","arguments":{"script":"part = box(0.014, 0.014, 0.036, z0=0) | union(box(0.060, 0.014, 0.010, z0=0.036))","printer":"bambu_p1s","out":"mcp/t.3mf","heatmap":"mcp/t.png"}}}
```

The response text (trimmed here, but the field names and values are real):

```json
{
  "ok": true,
  "printable": true,
  "printer": "bambu_p1s",
  "material": "PLA",
  "unit_inferred": "m",
  "scale_to_mm": 1000,
  "out": "mcp/t.3mf",
  "heatmap": "mcp/t.png",
  "checks": {
    "watertight": "pass",
    "build_volume": "pass",
    "wall_thickness": "pass",
    "overhangs": "pass",
    "bridges": "pass",
    "floating_islands": "pass",
    "bed_adhesion": "pass",
    "clearance": "pass",
    "cavities_and_ams": "pass"
  },
  "stats": {
    "size_mm": [60, 46, 14],
    "est_mass_g": 7.24,
    "est_print_time_min": 13.1,
    "min_wall_mm": 10
  },
  "issues": [],
  "orientation": {
    "rotated_from_input": true,
    "source": "canonical_+y",
    "candidates_evaluated": 14,
    "score": -36.39,
    "rotation_deg": [-90, 0, 0]
  }
}
```

The agent now knows three things without opening a file browser: the part is
printable, the oriented size is 60 x 46 x 14 mm, and the server wrote both the
3MF and the PNG. The image block in the same response shows the green heatmap
if the client renders it.

Note the `unit_inferred` and `scale_to_mm` fields. The script uses meters
(`0.060`), and the server reports the 1000x conversion explicitly. If a caller
passes millimeters without `"unit":"mm"`, those fields are the first place to
look when the part comes out 1000x too large.

## Errors are data, not crashes

An agent loop needs failures to be observable. The server returns protocol
errors as JSON-RPC errors (`-32700` parse error, `-32600` invalid request,
`-32601` unknown method, `-32602` invalid params) and tool failures as a normal
result with `isError: true`:

```json
{"jsonrpc":"2.0","id":9,"method":"tools/call","params":{"name":"print_export","arguments":{"script":"b = box(0.02, 0.02, 0.01, z0=0)"}}}
```

```json
{
  "jsonrpc": "2.0",
  "id": 9,
  "result": {
    "content": [
      { "type": "text", "text": "Export: Missing required argument 'out'." }
    ],
    "isError": true
  }
}
```

The process stays alive. The next request gets a normal response. That is the
difference between an agent tool and a script that exits on the first bad
argument.

## Same engine, three surfaces

`sculta-print --mcp` is the print-specific surface. The core `sculta-mcp` server
exposes `eval`, `inspect`, `tx`, and `export` for general modeling, and the
`sculta` CLI exposes the same engine for humans. The print addon is opt-in and
kept out of the core assemblies, so an agent that only needs modeling does not
pay for the printer catalog or the DFM engine.

If you want to reproduce the session above, start the server and paste the
four request lines into it. If you want the full argument tables and the
human-readable walkthrough, see the [user manual](../USER-MANUAL.md). If you
want to see the failure that motivated the orientation step, read [the T that
printed in mid-air](02-print-readiness.md).
