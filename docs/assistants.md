# Assistants

An AI assistant can ask for weather itself, through the [Model Context Protocol](https://modelcontextprotocol.io). It can only read.

## Connect

Add the address of the service with `/mcp` at the end, such as `https://weather.example/mcp`, to your assistant as a server with the transport HTTP. A client without a token learns from the answer where to sign in. The identity provider has to know the client, and the account needs the permission to read: [Operation](operation.md#assistants) has the settings.

## What it can do

| Tool | Answer |
|---|---|
| `get_weather` | The weather at a place for up to 62 days: a forecast for today and the nine days after it, and what is typical beyond |
| `get_climate` | The twelve typical months of a place |
| `get_history` | What was measured at a place on the same days in each of the last ten years |
| `find_climate` | Where the weather of a month is typically as wanted |
| `get_coverage` | The sources with their licenses, and how old their data are |

For example:

- "What will the weather be like at 47.5, 13.4 next weekend?"
- "Where within 1,000 km of Vienna is it at least 25 degrees and mostly dry in September?"
- "Was February in Vienna ever as warm as this year?"

The tools take coordinates and no names of places. Most assistants know the coordinates of a place, or have another tool for them. The elevation makes the answer better.

The store knows no warnings, no values of single hours, no temperature of the sea, and nothing about the time before the last ten years. The answers have the same values, notes and sources as the [API](api.md), with texts in English.

## Try it without an assistant

In [development](development.md) without an identity provider, the endpoint needs the header `X-WKP-Request: 1`:

```sh
npx @modelcontextprotocol/inspector --cli http://localhost:5190/mcp --transport http --header "X-WKP-Request: 1" --method tools/list
```
