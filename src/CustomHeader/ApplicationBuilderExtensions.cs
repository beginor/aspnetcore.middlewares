using System;
using Beginor.AspNetCore.Middlewares.CustomHeader;

namespace Microsoft.AspNetCore.Builder;

public static class ApplicationBuilderExtensions {

    public static IApplicationBuilder UseCustomHeader(this IApplicationBuilder app) {
        ArgumentNullException.ThrowIfNull(app);
        app.UseMiddleware<CustomHeaderMiddleware>();
        return app;
    }

}
