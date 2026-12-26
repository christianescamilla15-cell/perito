# Perito

[![ci](https://github.com/christianescamilla15-cell/perito/actions/workflows/ci.yml/badge.svg)](https://github.com/christianescamilla15-cell/perito/actions/workflows/ci.yml)
[![seguridad](https://github.com/christianescamilla15-cell/perito/actions/workflows/seguridad.yml/badge.svg)](https://github.com/christianescamilla15-cell/perito/actions/workflows/seguridad.yml)

[Español](README.md) · **English**

**The AI proposes. The rules decide.**

Perito is the claims system of a made-up insurer: it takes the report, classifies it, sets money aside, rules on it and pays
or rejects. An AI assistant reads what the customer wrote and suggests which clause applies, what is missing and what is
worth checking. It can't decide: its code has no way to change a claim, and a test checks that on the compiled program.

**[Try it: get the insurer to overpay](https://ch-demo-perito.vercel.app/?lang=en)**. You can swap the assistant for one that
lies and see how far it gets. It is the same program, running in your browser.

It is built with .NET 10, Semantic Kernel and PostgreSQL. The products, terms, people and claims are synthetic. The code and
the detailed docs are in Spanish; this page covers what you need to judge the project.

## Is the assistant any good?

I compared it with a program that uses no AI and just counts similar words. Both read the same thing, on 50 cases labelled
before the assistant was written.

| Did it cite the exact clause? | Language model | Counting words |
|---|---:|---:|
| With the right context | 90% | 86% |
| With another case's context | 42% | 37% |
| With no context | 0% | 0% |

- **At citing the clause, the model barely wins.** Where it helps is with exclusions: it finds 82% of the ones that need
  checking, against 45%, at the cost of more false alarms.
- **It doesn't answer from memory.** If it isn't given the clause, it doesn't make one up.
- **The whole measurement cost five US cents** at list price. The free tier's daily limit cut the two controls short, at 38
  and 40 cases.

[Report](eval/informe/groq.md) · [analysis of every failure](eval/analisis-groq.md) (both in Spanish). The model is
`gpt-oss-120b`, hosted by Groq.

## People don't talk like their policy

Nobody writes "material damage by collision"; they write "the front end folded up like an accordion". I wrote 43
reports like that in colloquial Mexican Spanish, labelled them before measuring anything, and compared which search brings the assistant the right clause:

| Searches by | Careful reports (50) | Colloquial reports (43) |
|---|---:|---:|
| Words | 98% | **33%** |
| Meaning | 100% | 91% |
| Both | 100% | **98%** |

So now it can search both ways. The model behind it runs on the operator's own machine; if it doesn't answer, triage goes on with
the word search and says so. [Report](eval/informe/busqueda.md) (in Spanish)

## How it is tested

| | |
|---|---|
| The policy's rules | [46 rules](docs/reglas.md), each with its own test. The worked examples come from the contract itself |
| Shortcuts | All 47 state changes that aren't allowed fail without leaving a trace |
| A hostile assistant | Six ill-intentioned proposals leave the claim unchanged |
| Messages between parts of the system | A repeated one is applied once, and two workers at the same time don't duplicate it |
| Personal data | Encrypted in the database. None of the known details were left in what was sent to the model |

That is 321 tests, using a real PostgreSQL where it matters. Every change also walks the whole demo page in Chrome, in both
languages.

## What it isn't

- **It isn't in production.** The public page runs in your browser, with no server or database. The API runs locally; its image
  and environment belong to a later stage.
- **An assistant that lies well does get through.** The rules stop what is impossible, not a claim type that is valid but false.
  Only the person who signs can catch that, and the page shows it.
- **I wrote the cases myself**, the colloquial ones too. They show whether something gets worse, not how it would do in production.
- **The colloquial set only measures the search**: which clauses the assistant receives, not what it answers with them.
- **It spots names by patterns.** One without any cue, as in "Pedro hit my car yesterday", slips through.

## License

MIT. See [LICENSE](LICENSE).
