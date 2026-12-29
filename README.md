# swibostyle-chat

English | [日本語](README.ja.md)

Building blocks for chat in which LLM agents and people talk in the same channels.

The parts are product-neutral. An application picks the packages it needs and adds its own features as extensions.

**Status: early design stage. No package has been published yet. Everything may change.**

## What it is meant to contain

- Participants, channels, messages and mentions, and how they are stored
- Running an agent's turn: assembling its context, calling tools, delivering its reply, and following up on promises it did not keep
- LLM providers, routing, and the contract with a separate process that runs local models
- Work mode: keeping confidential work inside its boundary when the same agent also talks outside it
- Connect: sharing a channel between separately run instances that have approved each other
- An MCP endpoint for agents that run outside the instance

The design records are in [docs/design/](docs/design/README.md) (in Japanese).

## Please reimplement rather than depend on this

This repository is an experimental implementation, built first for its maintainer's own applications. It is not supported: there are no compatibility promises and no commitment to fix anything.

Instead of using it directly, you are encouraged to read it as a reference and write your own implementation. If this project informed your work, it would be appreciated if you listed it among your own references, for example in a `REFERENCES.md` like [the one here](REFERENCES.md). This is a request, not a condition of the license.

## Use of AI

Most of the code and documentation in this repository is written by AI coding agents, directed and reviewed by the human maintainer.

- Commits written by an agent are authored by the agent and carry `Co-Authored-By:` trailers naming the agent and model, and the maintainer.
- Agents work under the rules in [AGENTS.md](AGENTS.md). In particular, other implementations are handled clean-room: the agent that reads another project's source does not write the corresponding code here.
- Review by the maintainer does not mean every line has been verified by hand. Treat the code accordingly.

## Building

Requires the .NET 10 SDK.

```sh
dotnet build  SwiboStyle.Chat.slnx
dotnet test   SwiboStyle.Chat.slnx
dotnet format SwiboStyle.Chat.slnx --verify-no-changes
```

## Contributing

Issues are welcome, but a response is not guaranteed. Code pull requests are not accepted.
See [CONTRIBUTING.md](CONTRIBUTING.md) for the details and the reasons.

## Documents

| File | Purpose |
| --- | --- |
| [AGENTS.md](AGENTS.md) | Working rules for coding agents and humans (in Japanese) |
| [docs/design/](docs/design/README.md) | Design decisions and their reasons (in Japanese) |
| [CONTRIBUTING.md](CONTRIBUTING.md) | How issues and outside code are handled |
| [REFERENCES.md](REFERENCES.md) | Specifications and other projects consulted during design |
| [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) | Licenses of code and packages that ship with this project |
| [SECURITY.md](SECURITY.md) | How to report a vulnerability |

## License

[MIT](LICENSE)
