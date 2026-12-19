namespace DownloadManager.App.Downloads;

internal static class CollectionEndpoints
{
    internal sealed record Edit(string? Name, bool? Pinned, bool IsFolder = false, long? ParentId = null);
    internal sealed record Move(long? ParentId, bool Pinned, long? BeforeId);

    public static void MapCollectionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/collections", (DownloadStore store) => Results.Ok(store.Collections()));
        app.MapPost("/api/collections", (Edit body, DownloadStore store) => Save(null, body, store));
        app.MapPatch("/api/collections/{id:long}", (long id, Edit body, DownloadStore store) => Save(id, body, store));
        app.MapPost("/api/collections/{id:long}/move", (long id, Move body, DownloadStore store) =>
        {
            store.MoveEntry(id, body.ParentId, body.Pinned, body.BeforeId);
            return Results.NoContent();
        });
        app.MapDelete("/api/collections/{id:long}", (long id, DownloadStore store) =>
        {
            store.DeleteCollection(id);
            return Results.NoContent();
        });
    }

    static IResult Save(long? id, Edit body, DownloadStore store)
    {
        var name = body.Name?.Trim();
        if (name == "" || (name is null && (id is null || body.Pinned is null)))
            return Results.BadRequest(new { error = "bad_request", message = "Enter a collection name." });
        if (id != null && (body.ParentId != null || body.IsFolder))
            throw new InvalidPlacement("Use Move to change the folder.");
        var collection = store.SaveCollection(id, name, body.Pinned, body.IsFolder, body.ParentId);
        return id is null ? Results.Created($"/api/collections/{collection.Id}", collection) : Results.Ok(collection);
    }

    // Shared by the Download List, adding URLs and managing Collections.
    internal static async ValueTask<object?> Errors(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        try { return await next(context); }
        catch (InvalidPlacement e)
        {
            return Results.BadRequest(new { error = "invalid_placement", e.Message });
        }
        catch (MissingCollection e)
        {
            return Results.NotFound(new { error = "collection_not_found", e.Message, e.Id });
        }
        catch (CollectionNameTaken e)
        {
            return Results.Conflict(new { error = "collection_exists", e.Message, e.Id });
        }
        catch (SelectionChanged e)
        {
            return Results.Conflict(new { error = "changed", e.Message, e.Count });
        }
    }
}
