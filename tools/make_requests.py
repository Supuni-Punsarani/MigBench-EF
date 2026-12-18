"""Writes the exact message to give an AI assistant, for every prompt and database engine.

  python tools/make_requests.py          # writes scenarios/aistudy/requests/Pnn_<Engine>.txt

Paste one file into the assistant (a new chat each time, default settings), copy the whole answer into
scenarios/aistudy/outputs/<assistant>/<prompt>/<Engine>/run<N>/response.txt and note the model name and date in meta.json.
The wording is fixed in docs/RQ5_PartB_Protocol.md; the assistant never sees the data or the notes.
"""
import json, pathlib

root = pathlib.Path(__file__).resolve().parent.parent / "scenarios" / "aistudy"
NAMES = {"SqlServer": "SQL Server", "PostgreSql": "PostgreSQL"}
WRAPPER = """I have an ASP.NET Core application using Entity Framework Core 10 with {engine}. This is the current model:

{model}

I need this change: {request}

Write the EF Core migration (a C# class with Up and Down methods, with the [DbContext] and [Migration] attributes). Return only the code.
"""

out = root / "requests"
out.mkdir(exist_ok=True)
n = 0
for f in sorted((root / "prompts").glob("*.json")):
    d = json.loads(f.read_text(encoding="utf-8"))
    for provider in d["providers"]:
        text = WRAPPER.format(engine=NAMES[provider], model=d["model_before"].strip(), request=d["request"].strip())
        with open(out / f"{d['id']}_{provider}.txt", "w", encoding="utf-8", newline="\n") as fh:
            fh.write(text)
        n += 1
print(f"wrote {n} request file(s) to {out}")
