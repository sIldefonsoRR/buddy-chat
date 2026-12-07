using BuddyChat.Api;
using BuddyChat.Chatbot;
using Microsoft.AspNetCore.StaticFiles;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddApi(builder.Configuration, builder.Environment);
builder.Services.AddChatbot(builder.Configuration);

var app = builder.Build();

app.UseApi();
app.UseDefaultFiles();

var contentTypeProvider = new FileExtensionContentTypeProvider();
contentTypeProvider.Mappings[".onnx"] = "application/octet-stream";
app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = contentTypeProvider
});

app.MapApi();
app.Run();
