using Amazon.Lambda.Core;
using Newtonsoft.Json;
using ScanPay.DataModel.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.UpdateAddOnMenuItem
{
    public class Function : BaseLambdaClient
    {
        private const string OperationName = "UpdateAddOnMenuItem::FunctionHandler";

        public async Task<LambdaResponse> FunctionHandler(UpdateAddOnMenuItemRequest request, ILambdaContext context)
        {
            return await ExecApiAsync(
                context: context,
                correlationID: request?.CorrelationID ?? FormatValue.NewID(),
                request: request,
                operation: OperationName,
                action: async () =>
                {
                    await SubscriptionOperation.UpdateAddOnMenuItemAsync(request.ItemID, request.Item, context);
                    return LambdaResponseFactory.Success<LambdaResponse>();
                },
                accountID: request?.AccountID ?? "",
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "UpdateAddOnMenuItem",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                    ["account_id"] = request?.AccountID ?? "",
                });

        }
    }
}
