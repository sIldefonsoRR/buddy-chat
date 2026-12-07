# Project Recreation Prompt

Act as a senior .NET developer. Create a complete, runnable chatbot web app with the requirements below. Implement the files and code, not just a plan. Keep the solution small, use clear error handling, and document how to run it.

## Application

- Use ASP.NET Core Minimal APIs on .NET 11.
- Serve a responsive, accessible chat UI using static HTML, CSS, and vanilla JavaScript; do not require a frontend framework or API key.
- Use a local Ollama server for chat generation. Configure the model as `qwen2.5:3b` and the default Ollama URL as `http://localhost:11434`; allow both to be overridden through .NET configuration.
- Put the displayed chatbot name in `appsettings.json` under `Chatbot:Name`, with a reasonable default such as `Buddy`. Return it from a small configuration endpoint so the UI can use it in the page title, header, avatar, and greeting.
- Add `Chatbot:ResponseMode` configuration with `Stream` as the default and `Once` as the supported alternative. Expose the selected mode to the UI and have it use the streaming or non-streaming endpoint accordingly; reject invalid mode values clearly.
- Configure the maximum user message length with `Chatbot:MaxMessageLength` in `appsettings.json` (default `500`). Expose the effective value to the UI and enforce it consistently in the browser, regular chat endpoint, and streaming endpoint.
- Implement username/password authentication using a local `users.json` file containing a JSON array of users. Do not commit or bake `users.json` into the Docker image; ignore it in Git and Docker build contexts, and commit only a `users.example.json` template. Fail clearly at startup when the configured credential file is missing or invalid.
- Expose `POST /auth/login`, `GET /auth/session`, and `POST /auth/logout`. Use an HttpOnly, SameSite session cookie with an eight-hour lifetime, rate-limit login attempts, and require authentication for `/chatbot-info`, `/chat`, and `/chat/stream`. Add sign-in and sign-out controls to the browser UI; never expose or log submitted passwords.
- Add an accessible microphone button that is disabled by default and controlled by `Chatbot:SpeechRecognitionEnabled` in `appsettings.json` (default `false`). Expose the setting to the UI and hide the microphone unless enabled. When enabled, record audio in the browser and transcribe it locally with `onnx-community/whisper-tiny.en` Q4 ONNX model revision `3a6d57ee9c665610614068e8592d8baee0188181` using Transformers.js and ONNX Runtime Web/WASM. Download the required files from that fixed revision during the build, verify their checksums, and serve them as same-origin static assets. Also copy the ONNX Runtime Web WebAssembly files into the app's static files and point ONNX Runtime at them, because Transformers.js loads them from a CDN by default. Disable remote model loading so speech transcription works offline at runtime. Never upload recorded audio or silently fall back to cloud speech recognition. Document the one-time build-time download and that offline chat generation separately requires a local Ollama server/model. Request microphone access only after a user action, release the microphone after recording, and put the transcript in the message field for review before sending.
- Include a system prompt that identifies the assistant by its configured name and instructs it not to mention Ollama, Qwen, model names, providers, or its underlying technology.
- Use `HttpClient` dependency injection to call Ollama's `/api/chat` endpoint. Propagate cancellation tokens and parse Ollama's newline-delimited JSON response safely: treat `{"error":...}` lines, missing fields, and a stream that ends without `done: true` as failures. Add an `Ollama:IdleTimeoutSeconds` setting (default `60`) that ends a reply as a timeout when Ollama sends no new data for that long, resetting on every line, because `HttpClient.Timeout` stops applying once response headers arrive.
- Bind `Chatbot` and `Ollama` settings to options classes and validate them at startup, including that `Ollama:BaseUrl` is an absolute HTTP(S) URL.

## Project organization

- Keep HTTP endpoint definitions, API DTOs, and API configuration under `Api/`.
- Keep credential file loading and validation under `Authentication/`.
- Keep the chatbot service and its Ollama client configuration under `Chatbot/`.
- Use `Program.cs` only to compose/register these features and configure the web host.

## HTTP behavior

- `POST /chat` accepts JSON shaped as `{"message":"..."}` and returns JSON shaped as `{"reply":"..."}`.
- `POST /chat/stream` accepts the same request and streams generated text to the browser as Server-Sent Events. Emit each text chunk as a JSON `token` in a `data:` event and flush it promptly, and finish with an `event: done`. Send streaming errors as an `event: error` with a JSON error payload when the response has already started.
- Validate that messages are non-empty and no longer than the configured maximum; return HTTP 400 for invalid input.
- Return clear HTTP errors: 503 when Ollama is unavailable, 504 when it times out, and 502 when it reports an error or returns malformed, incomplete, or empty data. Log Ollama's error details on the server instead of returning them. Do not silently substitute canned responses.
- Render user messages as plain text with `textContent`. Render assistant Markdown, including fenced code blocks, with Marked and sanitize the generated HTML with DOMPurify; block remote images and embeds. During streaming, show plain text and apply Markdown formatting after the reply completes.

## Docker

- Provide a multi-stage Dockerfile for the .NET app and a Docker Compose setup containing the app and Ollama.
- Build the browser bundle in a Node/Vite stage and include it in the .NET app image.
- Make Ollama check its persistent model volume at startup and pull `qwen2.5:3b` only when it is missing.
- Keep Ollama available to the app on the Compose network, persist its model data in a named volume, and make the app wait until Ollama is healthy and the model is available.
- Mount the host `users.json` into the app container read-only; never copy it into the image.
- Expose the web app on host port 8080 by default, configurable through `CHATBOT_PORT` so a host-port conflict can be resolved without stopping another service. Document `docker compose up --build`, the port override, and how to stop the stack.

## Documentation and verification

- Include a README with the architecture, local development instructions, Docker Compose instructions, configuration options, build-time Whisper download and first-start Ollama download behavior, and offline deployment requirements.
- Document how to create `users.json` from the committed sample, the authentication endpoints and protected routes, and how to select another host port if 8080 is occupied.
- Generate a CycloneDX SBOM as part of the frontend build, deterministically so it only changes when its inputs do, covering the .NET framework, npm dependency tree, container images, both AI models, and the bundled Whisper and ONNX Runtime files with their pinned revision or version, byte sizes, and SHA-256 hashes.
- Build the .NET project and run relevant checks. Verify authentication, the streaming contract, and error handling where practical, using a mock Ollama endpoint if a real model download is not appropriate. Verify that `users.json` is ignored and not included in the Docker build context.
