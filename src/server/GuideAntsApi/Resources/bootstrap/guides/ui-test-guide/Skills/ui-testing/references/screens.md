# Reference index

Map from what you are about to test to the one file that carries the expectation. Load the area file, not this index's neighbours: each file is self-contained apart from `conventions.md`.

| If the check touches… | Read |
|---|---|
| any URL, who may reach it, guard bounces, the 404 | `routes.md` |
| dialogs, context menus, tabs-as-buttons, `data-tour-id` locators, keyboard/drag/file-picker limits, toasts, BLOCKED-code attribution | `conventions.md` — read once per session |
| sign-in, registration, pending approval, forced password change, OAuth hand-off, CLI authorize, terms/privacy, the public guide viewer | `auth.md` |
| header bar and its icons, Home, Projects list, All Conversations, Usage, New Project, Edit Project/Notebook | `navigation.md` |
| Settings tabs (including **Sandbox**), Personalization, Users, Connections, Models & Runtime, Services, Infrastructure, Telemetry, System guides | `settings.md` |
| project workspace: layout header, sidebar sections (Notebooks / Files / Job Schedule / Guide Authorization / Guides), content pane by selection, notebook creation dialog | `project.md` |
| notebook workspace: Conversations and Files sidebar, chat composer and message cells, Admin service toolbar, file preview overlay and route | `notebook.md` |
| Guides & Assistants dashboards (project **and** global), guide/assistant cards, guide & assistant editor tabs, Publish dialog, guide usage report | `guides.md` |

Not yet covered, and treated as unmapped: **per-provider Settings forms** (Anthropic, Azure OpenAI, Gemini, Hugging Face, Llama.cpp, OpenAI, OpenAI-compatible, Open Router) and **field-level detail inside the guide editor tabs** (Configuration parameters, Tools → Connectors/OpenAPI, Skills, Crew, Environment, Authentication) and the **publish dialog's per-tab fields**. For these, delegate as an observation task: state the tab and sub-tab you expected the control on, cite the snapshot, and record `BLOCKED / target-not-found` if it is not there. Do not infer the field from how such apps usually behave.

When you work an unmapped area, write down what you observed and hand it back — that observation is the raw material for the next reference file.
