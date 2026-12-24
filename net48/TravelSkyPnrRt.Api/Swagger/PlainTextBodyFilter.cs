using System;
using System.Web.Http.Description;
using Swashbuckle.Swagger;

namespace TravelSkyPnrRt.Api.Swagger;

/// <summary>
/// 把 /api/pnr/parse/text 在 Swagger 文档里声明为 text/plain 请求体，
/// 否则 Swashbuckle 会因FromBody参数缺失而不展示该接口的请求体。
/// </summary>
public sealed class PlainTextBodyFilter : IOperationFilter
{
    public void Apply(Operation operation, SchemaRegistry schemaRegistry, ApiDescription apiDescription)
    {
        if (!apiDescription.RelativePath.Contains("parse/text")) return;

        operation.consumes?.Clear();
        operation.consumes?.Add("text/plain");
        operation.parameters = new[]
        {
            new Parameter
            {
                name = "body",
                @in = "body",
                description = "RT 原文（直接粘贴，text/plain）",
                required = true,
                type = "string",
            },
        };
    }
}
