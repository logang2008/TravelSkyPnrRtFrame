using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace TravelSkyPnrRt.Api.Swagger;

/// <summary>
/// 让 Swagger 页面的 /parse/text 接口出现文本输入框。
/// 不用 Accepts 元数据，是为了不限制实际请求的 Content-Type。
/// </summary>
public sealed class PlainTextBodyFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        if (context.ApiDescription.RelativePath != "api/pnr/parse/text") return;

        operation.RequestBody = new OpenApiRequestBody
        {
            Required = true,
            Description = "RT 原文",
            Content = new Dictionary<string, OpenApiMediaType>
            {
                ["text/plain"] = new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String } },
            },
        };
    }
}
