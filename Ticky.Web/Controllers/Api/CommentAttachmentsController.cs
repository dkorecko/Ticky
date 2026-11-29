using Ticky.Base.DTOs.Api;

namespace Ticky.Web.Controllers.Api;

/// <summary>
/// Files posted with a comment. They are listed with the comment, and downloaded and deleted like the card's own
/// attachments (see <c>CardAttachmentsController</c>), but only the comment's author can add or delete them.
/// </summary>
[Route(Constants.Api.RoutePrefix + "/cards/{cardId:int}/comments/{commentId:int}/attachments")]
[Tags("Attachments")]
[ProblemResponse(StatusCodes.Status404NotFound)]
public class CommentAttachmentsController(AttachmentService attachmentService) : ApiControllerBase
{
    /// <summary>Upload a file to a comment</summary>
    /// <remarks>
    /// Adds a file to a comment you wrote, sent as `multipart/form-data` in a field named `file`, up to 15 MB. Post the
    /// comment first, then upload each of its files. For example: `curl -F "file=@screenshot.png"
    /// …/cards/12/comments/40/attachments`. Download or delete it through the card's attachments. Only with a read and
    /// write token: a signed-in browser uploads through the app itself.
    /// </remarks>
    /// <param name="cardId">The card's id.</param>
    /// <param name="commentId">The comment's id.</param>
    /// <param name="file">The file.</param>
    /// <response code="201">The new attachment.</response>
    /// <response code="400">No file was sent, it's larger than 15 MB, or the comment already has 20 files.</response>
    /// <response code="403">The token is read-only, the request has no token, or someone else wrote the comment.</response>
    /// <response code="404">The card or comment doesn't exist, or you aren't a member of the card's board or project.</response>
    [HttpPost]
    [ApiWrite(tokenOnly: true)]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(Constants.Limits.MAX_UPLOAD_REQUEST_SIZE)]
    [RequestFormLimits(MultipartBodyLengthLimit = Constants.Limits.MAX_UPLOAD_REQUEST_SIZE)]
    [ProblemResponse(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<AttachmentDTO>(StatusCodes.Status201Created)]
    public async Task<ActionResult<AttachmentDTO>> Upload(int cardId, int commentId, IFormFile? file)
    {
        if (file is null)
            return Invalid(nameof(file), "Send the file in a form field named file.");

        await using var content = file.OpenReadStream();
        var result = await attachmentService.AddToCommentAsync(
            cardId,
            UserId,
            commentId,
            new AttachmentService.Upload(content, file.FileName, file.Length)
        );

        if (await FailureOrNotifyAsync(result, cardId) is { } refused)
            return refused;

        return CreatedAtAction(
            nameof(CardAttachmentsController.Download),
            "CardAttachments",
            new { cardId, attachmentId = result.Value!.Id },
            result.Value.ToDto()
        );
    }
}
