# C# & .NET Foundations

Beginner prerequisite course for the StudyApp AI integration docs: from a first C# program to
ASP.NET Core and EF Core, with exercises and solutions. Published to Docat at
<https://ai-docs.maon.co.ke/#/csharp-basics/latest>.

```bash
npm install
npm run dev        # http://localhost:4321
npm run build && npm run check   # links + anchors, including /doc/studyapp/latest/... cross-links
npm run publish    # build with base /doc/csharp-basics/<version>/ and upload to Docat
```

Credentials: `documentation-csharp/.env`, or falls back to `../documentation/.env`
(`DOCAT_USER`, `DOCAT_PASSWORD`).

Links to the StudyApp docs are written as `/doc/studyapp/latest/<page>/`; the link checker
verifies them against `../documentation/dist` when that site has been built.
