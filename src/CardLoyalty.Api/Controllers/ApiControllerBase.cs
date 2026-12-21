namespace CardLoyalty.Api.Controllers;

[ApiController]
[Produces("application/json")]
public abstract class ApiControllerBase : ControllerBase
{
    protected ApiControllerBase(IMediator mediator) => Mediator = mediator;

    protected IMediator Mediator { get; }

    /// <summary>Sends a request through MediatR and wraps the result in the standard envelope.</summary>
    protected async Task<ApiResultModel<T>> Send<T>(IRequest<T> request) =>
        ApiResult.Ok(await Mediator.Send(request, HttpContext.RequestAborted));
}
