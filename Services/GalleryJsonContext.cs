using System.Text.Json.Serialization;
using VsixDownloader.Models;

namespace VsixDownloader.Services;

[JsonSourceGenerationOptions(PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(GalleryResponse))]
[JsonSerializable(typeof(GalleryQueryRequest))]
internal partial class GalleryJsonContext : JsonSerializerContext
{
}
