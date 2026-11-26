---
title: "Welcome & how to use this guide"
description: "Who this guide is for, how lessons are structured, and how it connects to the StudyApp AI integration documentation."
sidebar:
  order: 1
---

This guide teaches **C# and .NET from zero** to the level you need to read and modify
[StudyApp](/doc/studyapp/latest/), a real AI application with an ASP.NET Core backend, a
Postgres database and AI models.

## Who it's for

- Interns and new developers who have never written C#.
- People who know another language (Python, JavaScript, Java) and want the C# way of doing
  things.

You don't need any prior programming experience, but you do need curiosity and about 30–60
minutes per lesson.

## How each lesson works

1. **Concept**: what it is and why it exists, in plain words.
2. **Code**: small, complete examples you can copy into a project and run.
3. **Common mistakes**: the traps beginners fall into.
4. **Where StudyApp uses this**: a link to the real code in the StudyApp docs.
5. **Exercises**: 2–4 tasks, with solutions hidden behind a click.

:::tip[Type the code, don't paste it]
Typing builds muscle memory and makes you notice details (semicolons, braces, capital letters)
that you'd otherwise skim over.
:::

## Boxes you'll see

:::note[Terminology]
New words and what they mean.
:::

:::caution[Common mistake]
Something that trips up most beginners.
:::

:::tip[Where StudyApp uses this]
A pointer into the StudyApp codebase, showing the feature in production code.
:::

## Suggested pace

| Week | Chapters | Goal |
|---|---|---|
| 1 | Start, 1, 2 | Write programs with classes and methods |
| 2 | 3, 4, 5 | Read modern C# code comfortably |
| 3 | 6, 7 | Async code, dependency injection, calling HTTP APIs |
| 4 | 8, 9, 10 | Build a small web API with a database, then start the StudyApp docs |

## When you get stuck

- Read the **error message** slowly. C# compiler errors are precise: they give a file, a line
  and a code like `CS0103`. Searching the code usually explains it.
- Use `Console.WriteLine` to print values and check what's really happening.
- Shrink the problem: copy the failing bit into a tiny new program.
