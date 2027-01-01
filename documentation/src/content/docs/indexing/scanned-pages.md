---
title: "Scanned pages"
description: "How PDFs that are only pictures of text are read, and when a page may leave the server."
sidebar:
  order: 6
---

A scanned PDF holds photographs of pages, so there is no text to extract. StudyApp reads such pages with
**OCR** (optical character recognition) during indexing.

## The flow

1. `PdfTextExtractor` lists pages with no words in `ExtractionResult.ScannedPages`.
2. `PdfPageRenderer` draws each page at 300 DPI with PDFium. Drawing the page, instead of pulling out its
   embedded pictures, works for every image format. Blank pages stop here.
3. `TesseractOcr` runs the `tesseract` program and gets every word with a confidence from 0 to 100.
4. If the page's average is below `Ocr:MinConfidence` **and** an admin has set up an online reader, the page
   goes to that vision model and its answer replaces the local text.
5. `TextExtractor` puts the paragraphs where the page was, so citations still say `p.12`.

Up to four pages are read at once. The user's queue waits for a long book to finish; see
[Known gaps](../../operations/known-gaps/).

## What leaves the server

| AI settings → Scanned pages | Clear pages | Badly read pages |
|---|---|---|
| Keep the server's text (default) | stay | stay |
| Ask DeepSeek, Gemini, … | stay | sent to that service |

Using an online **chat** model does not change this table. If the online reader fails, for example because the
account has no credit, the document keeps the local text and the rest of its pages are not sent.

## When it goes wrong

| What you see | Why |
|---|---|
| "the server has no text recognition (Tesseract) installed" | Install it, or set `Ocr:TesseractPath`. The Docker image includes it |
| Wrong letters in another language | Install that language and set `Ocr:Languages` |
| Handwriting is missing or wrong | Tesseract reads print. Set up an online reader, then re-index the document |
