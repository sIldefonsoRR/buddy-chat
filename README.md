# Chatbot

A small ASP.NET Core web chatbot backed by a local Ollama model. It does not require an API key or an external AI service.

## Architecture

```mermaid
flowchart LR
    User[User] <--> Page["Chat UI<br/>wwwroot/index.html + app.js"]
    Page -->|POST /chat or /chat/stream| Api["ASP.NET Core endpoints<br/>Api/"]
    Page -->|GET /chatbot-info| Api
    Config["appsettings.json"] --> Api
    Api -->|"stream tokens"| Bot["Chatbot service<br/>Chatbot/"]
    Bot -->|"Ollama /api/chat<br/>stream: true"| Model["Ollama<br/>qwen2.5:3b"]
    Model -->|Token stream| Bot
    Bot -->|Server-sent events| Page
    Page -->|Microphone audio<br/>on device| Whisper["Browser-local Whisper<br/>Transformers.js + ONNX Runtime"]
    Whisper -->|Transcript| Page
    Build["npm run build<br/>Node + Vite"] -->|Downloads pinned Q4 model| Assets["wwwroot/models/"]
    Assets -. bundled and served locally .-> Whisper
```

## Project organization

- `Api/` contains HTTP endpoints, API models, and API/authentication configuration.
- `Authentication/` contains credential loading and validation.
- `Chatbot/` contains the Ollama-backed chatbot service and its HTTP client configuration.
- `Program.cs` wires these features together and configures static file serving.

## Run locally

Requires the .NET 11 SDK, Node.js 22+, and npm.

Create a local user credentials file before starting the app:

```sh
cp users.example.json users.json
```

Edit `users.json` with one or more usernames and strong passwords in a JSON array. This local file is ignored by Git and excluded from Docker build contexts; do not commit it. The app reads it at startup. Set `Authentication__UsersFile` to use a different path.

```sh
npm ci
npm run build
dotnet run
```

Open the local address printed by `dotnet run` and sign in with a user from `users.json`. `POST /auth/login` creates an eight-hour, HttpOnly same-site session cookie and is limited to 10 attempts per minute per client IP; `GET /auth/session` checks the cookie and `POST /auth/logout` ends the session. The `/chatbot-info`, `/chat`, and `/chat/stream` APIs require an authenticated session. See [Auth.http](./Auth.http) for example requests. The chat page streams replies as they are generated and renders the assistant's Markdown, including fenced code blocks, after each reply completes. It uses Marked to parse Markdown and DOMPurify to sanitize the generated HTML; remote images and embedded media are blocked. User messages are displayed as plain text. The `POST /chat` endpoint remains available for non-streaming JSON replies.

`POST /chat/stream` sends each chunk as `data: {"token":"..."}` and ends with `event: done`. If Ollama fails after the stream has started, it sends `event: error` with `{"error":"..."}` instead; a stream that ends without `done` is shown as cut off. Ollama failures map to clear HTTP errors: 503 when Ollama is unreachable or drops the connection, 504 when it times out (no response within 2 minutes, or no new data for `Ollama:IdleTimeoutSeconds` once it has started replying), and 502 when it reports an error, returns a non-success status, malformed or incomplete data, or an empty reply. Ollama's own error text is logged on the server and not sent to the browser.

Set the chatbot's displayed name in the `Chatbot:Name` setting in `appsettings.json`.
Choose how replies appear with `Chatbot:ResponseMode`: `Stream` (default) writes the response progressively, while `Once` displays it after generation completes. Set `Chatbot:MaxMessageLength` to configure the maximum user message length (default `500`), and `Chatbot:SpeechRecognitionEnabled` to enable browser speech input (default `false`, so the microphone button is hidden). These settings can also be supplied as environment variables, for example `Chatbot__ResponseMode=Once`, `Chatbot__MaxMessageLength=1000`, or `Chatbot__SpeechRecognitionEnabled=true`. All `Chatbot` and `Ollama` settings are validated at startup: an empty name or model, a response mode other than `Stream` or `Once`, a non-positive message limit, or an `Ollama:BaseUrl` that is not an absolute HTTP(S) URL stops the app with a message naming the setting.
When enabled, the microphone button records audio in the browser and transcribes it locally with the English `whisper-tiny.en` model using Transformers.js and ONNX Runtime Web. `npm run build` downloads the Q4 model from pinned revision `3a6d57ee9c665610614068e8592d8baee0188181` and its tokenizer/configuration files from Hugging Face, verifies their hashes, and places them in `wwwroot/models/` (98,425,356 bytes, about 94 MiB). It also copies the ONNX Runtime Web WebAssembly files from `node_modules` into `wwwroot/wasm/` (about 39 MiB), so the speech runtime is served by the app rather than a CDN. Docker builds include these files automatically. At runtime, transcription uses only the bundled same-origin model and runtime files; remote model loading is disabled and audio is never uploaded. Build the image or run `npm run build` before `dotnet publish`, then transfer the output to deploy speech transcription without internet access. This offline guarantee applies to speech: chat generation still requires Ollama and its `qwen2.5:3b` model to be available locally. Microphone permission and a browser with Web Audio and AudioWorklet support are required. The transcript is placed in the message field for review before sending.

## Run with Docker Compose

Start both the chatbot and Ollama:
```sh
cp users.example.json users.json
# Edit users.json with your own credentials before starting.
docker compose up --build
```

The app is available at <http://localhost:8080> by default. If host port 8080 is already in use, choose another host port without stopping the service that owns it:

```sh
CHATBOT_PORT=8081 docker compose up --build
```

Then open <http://localhost:8081>. `CHATBOT_PORT` changes only the host port; the app still listens on port 8080 inside the container. `users.json` is mounted read-only into the container and is not included in the image. On startup, Ollama checks its persistent data volume and downloads `qwen2.5:3b` if it is missing. The chatbot starts after the model is available. The first startup may take a while while the model downloads. For a fully disconnected deployment, preload the Ollama model in its volume as well as building and transferring the chatbot image.

Stop the services with `Ctrl+C`; run `docker compose down` to stop and remove the containers. The `ollama_data` volume preserves the model between runs.

## Run locally with Ollama

A local Ollama server with `qwen2.5:3b` is required:

In one terminal, start Ollama:

```sh
ollama serve
```

In another terminal, pull the model and run the app:

```sh
ollama pull qwen2.5:3b
dotnet run
```

By default, the app connects to Ollama at `http://localhost:11434`. Override the address or model using `Ollama__BaseUrl` and `Ollama__Model` environment variables. `Ollama:IdleTimeoutSeconds` (default `60`, between 1 and 86400) ends a reply when Ollama sends no new data for that long after it starts responding; the timer resets on every streamed chunk, so long replies that keep streaming are never cut off. The configured message limit is shared by the chat endpoints and browser input.

## Azure Container Apps

Equivalent Bicep and Terraform templates are in [infra/azure/](./infra/azure/). They deploy the public chatbot, internal-only Ollama, Log Analytics, and an Azure Files share to persist Ollama's model. The region defaults to `westeurope`. The templates expect an existing resource group, prebuilt and pushed chatbot/Ollama images, and an existing RBAC-enabled Key Vault secret whose value is the contents of `users.json`. The templates grant the chatbot's managed identity access to that secret and mount it into the container without putting credential contents in the templates.

Build and push both images to a container registry before deployment. The Ollama image must use this repository's `Dockerfile.ollama` so it downloads the configured model and uses the persistent model mount. Public images can be used directly. For a private Azure Container Registry, provide its resource ID and login server so the templates grant the app identities `AcrPull`.

Create or update the Key Vault secret without printing its value:

```sh
az keyvault secret set --vault-name "<vault-name>" --name users-json --file users.json --output none
```

Deploy with Bicep from the repository root:

```sh
az deployment group create \
  --resource-group "<resource-group>" \
  --template-file infra/azure/main.bicep \
  --parameters chatbotImage="<chatbot-image-uri>" \
               ollamaImage="<ollama-image-uri>" \
               keyVaultResourceId="<key-vault-resource-id>" \
               usersJsonSecretUri="<key-vault-secret-uri>"
```

Or deploy with Terraform:

```sh
cd infra/azure
terraform init
terraform apply \
  -var="resource_group_name=<resource-group>" \
  -var="chatbot_image=<chatbot-image-uri>" \
  -var="ollama_image=<ollama-image-uri>" \
  -var="key_vault_id=<key-vault-resource-id>" \
  -var="users_json_secret_uri=<key-vault-secret-uri>"
```

For a private ACR, additionally pass `containerRegistry` to Bicep as an object with `resourceId` and `server`, or `container_registry` to Terraform with `resource_id` and `server`. Public image URIs need no registry settings. The deployment identity needs permission to create role assignments on the Key Vault and, when supplied, ACR. The chatbot URL is returned as an output. Ollama runs as one 4-vCPU/8-GiB replica and pulls its configured model on startup; allow time for the initial download. This always-on capacity and Azure Files/Log Analytics incur Azure charges. Use **either** Bicep or Terraform for a resource group, not both. Terraform state includes infrastructure secrets such as the storage account key, so use an encrypted, access-controlled remote state backend and keep local state out of version control.

## Software bill of materials

The project dependency inventory is in [sbom.cdx.json](./sbom.cdx.json) in CycloneDX 1.6 JSON format. `npm run build` regenerates it with `scripts/generate-sbom.mjs` (or run `npm run sbom` on its own after a build). It includes the .NET framework, the full npm dependency tree from `package-lock.json`, declared container images, both language models, and every bundled Whisper and ONNX Runtime file with its size and SHA-256 hash. The output has no timestamp or random serial number, so it only changes when a dependency or bundled file changes; commit it when it does. The image tags are not pinned to digests, so regenerate the SBOM from the built images for a release-specific inventory.
